// Filters, date shortcuts, URL parameters and downloads as dashboards brought from ArcGIS write them
// (research/dashboards-corpus.md, 2026-12-14). Shapes are written here by hand after the corpus; no customer's item is
// copied. Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const D = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "dashboard-core.js"));

const rule = (operator, constraint, type = "date", name = "t") => ({ type: "filterRule", field: { name, type }, operator, constraint });
const NOW = new Date(2026, 11, 14, 12, 0, 0); // a Monday, local time
const ts = d => D.timestamp(d);

// ------------------------------------------------------------------------------------------------- filter operators

test("relative date rules are measured back and forward from now, in every unit the corpus writes", () => {
  assert.equal(D.filterSql(rule("is_within_last", { type: "relativeDate", unit: "hour", value: 3 }), NOW),
    `t >= ${ts(new Date(2026, 11, 14, 9))} AND t <= ${ts(NOW)}`);
  assert.equal(D.filterSql(rule("is_within_last", { type: "relativeDate", unit: "d", value: "30" }), NOW),
    `t >= ${ts(new Date(2026, 10, 14, 12))} AND t <= ${ts(NOW)}`);
  assert.equal(D.filterSql(rule("is_before_last", { type: "relativeDate", unit: "year", value: 1 }), NOW), `t < ${ts(new Date(2025, 11, 14, 12))}`);
  assert.equal(D.filterSql(rule("is_within_next", { type: "relativeDate", unit: "week", value: 2 }), NOW),
    `t >= ${ts(NOW)} AND t <= ${ts(new Date(2026, 11, 28, 12))}`);
  assert.equal(D.filterSql(rule("is_after_next", { type: "relativeDate", unit: "month", value: 1 }), NOW), `t > ${ts(new Date(2027, 0, 14, 12))}`);
  assert.throws(() => D.filterSql(rule("is_within_last", { type: "relativeDate", unit: "fortnight", value: 1 }), NOW), /unit/);
});

test("a date constraint is read from value, from date text, and from its parts with the month counted from zero", () => {
  const day = new Date(2020, 2, 26);
  assert.equal(D.constraintMoment({ date: "2020-03-26" }).getTime(), day.getTime());
  assert.equal(D.constraintMoment({ year: 2020, month: 2, date: 26, hours: 0 }).getTime(), day.getTime());
  assert.equal(D.constraintMoment({ value: day.getTime() }).getTime(), day.getTime());
  assert.equal(D.constraintMoment({}), null);
});

test("on-or-after and before take a day's or a period's whole range, never a comparison with NULL", () => {
  const start = new Date(2020, 2, 1), next = new Date(2020, 2, 2);
  assert.equal(D.filterSql(rule("is_on_after", { type: "date", date: "2020-03-01" }), NOW), `t >= ${ts(start)}`);
  assert.equal(D.filterSql(rule("is_on_before", { type: "date", year: 2020, month: 2, date: 1 }), NOW), `t < ${ts(next)}`);
  assert.equal(D.filterSql(rule("is_after", { type: "date", date: "2020-03-01" }), NOW), `t >= ${ts(next)}`);
  assert.equal(D.filterSql(rule("is_before", { type: "period", value: "lastYear" }), NOW), `t < ${ts(new Date(2025, 0, 1))}`);
  assert.equal(D.filterSql(rule("is_on_after", { type: "period", value: "today" }), NOW), `t >= ${ts(new Date(2026, 11, 14))}`);
  assert.equal(D.filterSql(rule("is_on_before", { type: "period", value: "tomorrow" }), NOW), `t < ${ts(new Date(2026, 11, 16))}`);
  assert.equal(D.filterSql(rule("between", { type: "range", startValue: 5, endValue: 7 }, "esriFieldTypeInteger", "n"), NOW), "n BETWEEN 5 AND 7");
  // A plain value keeps its plain comparison.
  assert.equal(D.filterSql(rule("is_after", { value: 5 }, "esriFieldTypeInteger", "n"), NOW), "n > 5");
});

test("year to date ends now; begins_with and is_not_empty are read", () => {
  assert.equal(D.filterSql(rule("is_on", { type: "period", value: "yearToDate" }), NOW), `(t >= ${ts(new Date(2026, 0, 1))} AND t < ${ts(NOW)})`);
  assert.equal(D.filterSql(rule("begins_with", { value: "Ab" }, "esriFieldTypeString", "s"), NOW), "s LIKE 'Ab%'");
  assert.equal(D.filterSql(rule("is_not_empty", {}, "esriFieldTypeString", "s"), NOW), "(s IS NOT NULL AND s <> '')");
});

test("a field named in any script is queried, and a name with SQL in it is still refused", () => {
  assert.equal(D.field("año"), "año");
  assert.equal(D.field("確定日"), "確定日");
  assert.equal(D.field("Shape.STLength()"), "Shape.STLength()");
  assert.throws(() => D.field("a; DROP TABLE x"), /not a field name/);
  assert.throws(() => D.field("1abc"), /not a field name/);
});

// ------------------------------------------------------------------------------------------------- selections that are filters

test("a filter selection lands on the target's field and is not empty", () => {
  const selection = { filter: rule("is_within_last", { type: "relativeDate", unit: "day", value: 1 }, "date", "filterField"), now: NOW, label: "Last day" };
  assert.equal(D.emptySelection(selection), false);
  assert.equal(D.selectionPredicate(selection, { fieldMap: [{ source: "filterField", target: "reported" }] }, "filterField"),
    `reported >= ${ts(new Date(2026, 11, 13, 12))} AND reported <= ${ts(NOW)}`);
  assert.equal(D.selectionText(selection), "Last day");
  assert.equal(D.emptySelection(null), true);
  assert.equal(D.emptySelection({ values: [] }), true);
  assert.equal(D.emptySelection({ min: "", max: "" }), true);
});

test("a date selector's named options are read with their none option and display", () => {
  const raw = { type: "dateSelectorWidget", definedOptions: { type: "definedOptions", defaultSelection: "first", allowNone: true,
    noneLabel: "Any time", noneLabelPlacement: "last", displayType: "button_bar",
    namedFilters: [{ displayName: "Today", filter: { type: "filterGroup", condition: "OR", rules: [rule("is_on", { type: "period", value: "today" }, "date", "filterField")] } }, { displayName: "broken" }] } };
  const named = D.dateOptions(raw);
  assert.deepEqual(named.options.map(o => o.label), ["Today"]);
  assert.equal(named.none, true);
  assert.equal(named.noneLabel, "Any time");
  assert.equal(named.nonePlacement, "last");
  assert.equal(named.first, true);
  assert.equal(named.display, "button_bar");
  assert.equal(D.dateOptions({ datePickerOption: {} }), null);
  // Required selection means there is no "none".
  raw.definedOptions.requiredSelection = true;
  assert.equal(D.dateOptions(raw).none, false);
});

// ------------------------------------------------------------------------------------------------- URL parameters

function withParams(params) {
  return { version: "5.2.0", desktopView: { widgets: [
    { id: "ind", type: "indicatorWidget", datasets: [{ type: "serviceDataset", name: "main", dataSource: { type: "layerDataSource", itemId: "m1", layerId: "a" } }] },
  ], urlParameters: params } };
}
const toInd = { type: "parameterChanged", actions: [{ type: "filter", by: "whereClause", fieldMap: [{ sourceName: "filterField", targetName: "REGION" }], targetId: "ind#main" }] };

test("URL parameters are sources whose filters reach their targets", () => {
  const model = D.read(withParams([{ id: "p1", label: "region", type: "category", dataType: "string", operator: "is_in", events: [toInd] }]));
  assert.ok(model.urlSources.has("url:region"));
  const sels = D.urlSelections(model, "https://h/apps/dashboards/x#region=North,South");
  assert.deepEqual(sels["url:region"].values, ["North", "South"]);
  assert.equal(D.datasetCondition(model, "ind", "main", sels).where, "REGION IN ('North', 'South')");
  // The query string is read too, the fragment winning.
  assert.deepEqual(D.urlSelections(model, "https://h/x?region=East#region=West")["url:region"].values, ["West"]);
  assert.deepEqual(D.urlSelections(model, "https://h/x?REGION=East")["url:region"].values, ["East"]);
  assert.deepEqual(D.urlSelections(model, "https://h/x"), {});
});

test("numeric, date, extent and feature parameters read as their kinds, and a value of the wrong kind is ignored", () => {
  assert.deepEqual(D.urlSelection({ type: "numeric", valueType: "single", operator: "greater" }, "5").filter.operator, "greater");
  assert.deepEqual(D.urlSelection({ type: "numeric" }, "1,9"), { min: 1, max: 9, field: "filterField", fieldType: "esriFieldTypeDouble", label: "1 – 9" });
  assert.equal(D.urlSelection({ type: "numeric" }, "abc"), null);
  const d = D.urlSelection({ type: "date", operator: "between" }, "2020-01-01,2020-01-31");
  assert.equal(d.min, new Date(2020, 0, 1).getTime());
  assert.equal(d.max, new Date(2020, 1, 1).getTime() - 1000);
  const g = D.urlSelection({ type: "geometry", dataType: "extent" }, "10,40,11,41");
  assert.deepEqual(g.extent, { xmin: 10, ymin: 40, xmax: 11, ymax: 41 });
  const m = D.urlSelection({ type: "geometry" }, "0,0,111319.49,111325.14,102100");
  assert.ok(Math.abs(m.extent.xmax - 1) < 1e-6 && Math.abs(m.extent.ymax - 1) < 1e-4);
  assert.equal(D.urlSelection({ type: "geometry" }, "0,0,1,1,2154"), null);
  assert.deepEqual(D.urlSelection({ type: "feature", idFieldName: "CODE" }, "A1").values, ["A1"]);
  assert.equal(D.urlSelection({ type: "feature" }, "A1"), null);
  assert.equal(D.urlSelection({ type: "category" }, ""), null);
});

test("a parameter whose label could not be written in an address is left out", () => {
  const model = D.read(withParams([{ label: "has space", type: "category" }, { label: "ok", type: "category" }, { label: "ok", type: "numeric" }]));
  assert.deepEqual([...model.urlSources.keys()], ["url:ok"]);
  // Some items name a parameter by `name` instead.
  assert.deepEqual([...D.read(withParams([{ name: "route", type: "feature", idFieldName: "R" }])).urlSources.keys()], ["url:route"]);
});

// ------------------------------------------------------------------------------------------------- classic 27 sources

test("a classic 27 dataset naming 'map#layer' reads that map's layer, as the same source as the map's own", () => {
  const model = D.read({ version: 27, widgets: [
    { id: "map1", type: "mapWidget", itemId: "wm1" },
    { id: "t1", type: "tableWidget", datasets: [{ type: "serviceDataset", name: "main", dataSource: { id: "map1#roads_12" } }] },
  ] });
  assert.deepEqual(model.widgets.get("t1").datasets[0].source, { type: "layerDataSource", ownerId: "map1", layerId: "roads_12", itemId: "wm1" });
  assert.equal(D.sourceKey(model.widgets.get("t1").datasets[0].source), D.sourceKey({ type: "layerDataSource", itemId: "wm1", layerId: "roads_12" }));
});

// ------------------------------------------------------------------------------------------------- downloads

test("downloads follow the main dataset's flags", () => {
  assert.deepEqual(D.downloads({ raw: { datasets: [{ name: "main", allowSourceDownload: true, allowSummaryDownload: false }] } }), { source: true, summary: false });
  assert.deepEqual(D.downloads({ raw: {} }), { source: false, summary: false });
});

test("CSV quotes what needs it and defuses a formula", () => {
  const text = D.csv([{ name: "a", label: "Name" }, { name: "b", label: "Count" }],
    [{ a: 'say "hi", then', b: 3 }, { a: "=HYPERLINK(1)", b: null }, { a: "-2", b: -2 }, { a: "two\nlines", b: 0 }]);
  assert.equal(text, 'Name,Count\r\n"say ""hi"", then",3\r\n\'=HYPERLINK(1),\r\n\'-2,-2\r\n"two\nlines",0\r\n');
  assert.equal(D.fileName("<b>Sales</b> / 2026", "csv"), "Sales  2026.csv");
  assert.equal(D.fileName("", "csv"), "data.csv");
});

// ------------------------------------------------------------------------------------------------- the side panel

test("removing a widget takes it out of the side panel and out of the side panel's targets", () => {
  const sel = { id: "s1", type: "categorySelectorWidget", events: [{ type: "selectionChanged", actions: [{ type: "filter", targets: [{ targetId: "t1#main" }] }] }] };
  const raw = { version: "5.2.0", desktopView: { widgets: [{ id: "t1", type: "tableWidget" }], sidebar: { type: "sidebar", selectors: [sel, { id: "s2", type: "dateSelectorWidget" }] },
    layout: { rootElement: { type: "stackLayoutElement", elements: [{ type: "itemLayoutElement", id: "t1" }] } } } };
  D.removeWidget(raw, "t1");
  // An event left with no action goes with it.
  assert.deepEqual(raw.desktopView.sidebar.selectors[0].events, []);
  D.removeWidget(raw, "s2");
  assert.deepEqual(raw.desktopView.sidebar.selectors.map(w => w.id), ["s1"]);
});

test("an experience filter's selection is its SQL, on whatever it targets, and empty when no filter is on", () => {
  assert.equal(D.selectionPredicate({ where: "kind = 'park'" }, { fieldMap: [] }, null), "kind = 'park'");
  assert.equal(D.selectionPredicate({ where: "  " }, { fieldMap: [] }, null), null);
  assert.equal(D.emptySelection({ where: "kind = 'park'" }), false);
  assert.equal(D.emptySelection({ where: "" }), true);
});
