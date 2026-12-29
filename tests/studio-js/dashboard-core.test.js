// Studio's dashboards headless (ADR-320): the reader on both observed families, the queries widgets ask, the
// predicates selectors and actions add, the number formats, the HTML sanitiser and the designer's layout edits —
// on this project's own fixtures (tests/studio-js/fixtures), never on a customer's items. Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const fs = require("node:fs");

const D = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "dashboard-core.js"));
const fixture = name => JSON.parse(fs.readFileSync(path.join(__dirname, "fixtures", name), "utf8"));

const current = () => D.read(fixture("dashboard-current.json"));
const classic = () => D.read(fixture("dashboard-classic.json"));
// The shapes the Dashboards app wrote at 4.33.0 (ADR-320 condition 3, observed 2026-12-09), written out here by hand.
const observed = () => D.read(fixture("dashboard-433.json"));

// ------------------------------------------------------------------------------------------------- reading

test("the current family is read from desktopView: header selectors, body widgets, docking layout, theme object", () => {
  const m = current();
  assert.equal(m.family, "current");
  assert.equal(m.version, "4.30.0");
  assert.equal(m.theme, "light");
  assert.equal(m.header.title, "Park inspections");
  assert.deepEqual(m.header.selectors, ["sel-kind", "w-number", "w-date"]);
  assert.equal(m.widgets.get("sel-kind").place, "header");
  assert.equal(m.layout.kind, "stack");
  assert.equal(m.layout.dir, "col");
  assert.equal(m.layout.children.length, 3);
  assert.ok(m.arcadeItems.has("c0ffee00-0000-4000-8000-000000000001"));
  assert.deepEqual(m.unplaced, ["w-future"]);
});

test("the classic family is read from the top level: headerPanel, widgets, layout, theme string, settings", () => {
  const m = classic();
  assert.equal(m.family, "classic");
  assert.equal(m.version, 27);
  assert.equal(m.theme, "dark");
  assert.deepEqual(m.header.selectors, ["c-sel", "c-date"]);
  assert.equal(m.maxPaginationRecords, 20000);
  assert.deepEqual(m.unplaced, ["c-embed"], "a widget the layout does not place is still drawn, after it");
  assert.match(m.notices.join(" "), /not placed/);
});

test("the layout is read in reading order: a column's children left to right, a row's top to bottom, tabs in order", () => {
  assert.deepEqual(D.layoutIds(current().layout), ["w-indicator", "w-gauge", "w-list", "w-map", "w-table",
    "w-serial", "w-pie", "w-crews", "w-details", "w-legend", "w-rich", "w-embed"]);
  const tabs = classic().layout.children[0].children[1];
  assert.equal(tabs.kind, "tabs");
  assert.deepEqual(tabs.children.map(c => c.tabName), ["Stores", "Kinds"]);
});

test("every widget type the runtime draws is in a fixture, and anything else is named, not drawn", () => {
  const types = new Set([...current().widgets.values(), ...classic().widgets.values(), ...observed().widgets.values()].map(w => w.type));
  for (const type of Object.keys(D.DRAWN)) assert.ok(types.has(type), `${type} is in a fixture`);
  const future = current().widgets.get("w-future");
  assert.equal(future.drawn, false);
  assert.equal(D.typeName("sparkleWidget"), "sparkleWidget");
  assert.equal(D.typeName("histogramWidget"), "Histogram");
  assert.equal(D.typeName("tableWidget"), "Table");
});

test("actions are read in both shapes: the classic flat action with fieldMap, and the targets list", () => {
  const c = classic().widgets.get("c-sel").events[0].actions;
  assert.deepEqual(c[1].targets[0], { widgetId: "c-bar", dataset: "main", by: "whereClause", requiresSelection: false, fieldMap: [{ source: "depot", target: "store" }] });
  const t = current().widgets.get("w-list").events[0].actions;
  assert.deepEqual(t.map(a => a.type), ["zoom", "flashGeometry", "filter"]);
  assert.equal(t[0].targets[0].widgetId, "w-map");
  assert.equal(t[0].targets[0].dataset, null);
  assert.equal(t[2].targets[0].requiresSelection, true);
});

test("selection modes are read from selectionMode, actionMode and a selector's selection type", () => {
  assert.equal(classic().widgets.get("c-bar").multiple, true);
  assert.equal(current().widgets.get("w-pie").multiple, true);
  assert.equal(current().widgets.get("w-serial").multiple, false);
  assert.equal(current().widgets.get("sel-kind").multiple, true);
});

test("a JSON that is not an object reads as an empty dashboard rather than throwing", () => {
  const m = D.read(null);
  assert.equal(m.widgets.size, 0);
  assert.equal(m.layout, null);
});

// ------------------------------------------------------------------------------------------------- filters

test("a dataset's filter tree becomes SQL: nested groups, IN, NOT IN, NULL, and quotes doubled", () => {
  assert.equal(D.filterSql(current().widgets.get("w-indicator").datasets[0].filter), "status = 'open'");
  const sql = D.filterSql({ type: "filterGroup", condition: "OR", rules: [
    { type: "filterRule", field: { name: "kind", type: "esriFieldTypeString" }, operator: "is_in", constraint: { type: "values", values: ["bench", "o'clock"] } },
    { type: "filterRule", field: { name: "score", type: "esriFieldTypeInteger" }, operator: "is_not_in", constraint: { type: "values", values: [1, 2] } },
    { type: "filterRule", field: { name: "crew", type: "esriFieldTypeString" }, operator: "is_not_null", constraint: { type: "nil" } } ] });
  assert.equal(sql, "((kind IN ('bench', 'o''clock')) OR (score NOT IN (1, 2)) OR (crew IS NOT NULL))");
});

test("a period is a half-open range in the viewer's zone, written as UTC timestamps", () => {
  const now = new Date(2026, 10, 24, 15, 0, 0); // Tuesday 24 November 2026, local
  const [s, e] = D.period("thisMonth", now);
  assert.equal(s.getTime(), new Date(2026, 10, 1).getTime());
  assert.equal(e.getTime(), new Date(2026, 11, 1).getTime());
  const [ws] = D.period("thisWeek", now);
  assert.equal(ws.getDay(), 0);
  const [ls, le] = D.period("lastMonth", now);
  assert.equal(ls.getMonth(), 9);
  assert.equal(le.getMonth(), 10);
  const sql = D.ruleSql({ type: "filterRule", field: { name: "delivered", type: "esriFieldTypeDate" }, operator: "is_on", constraint: { type: "period", value: "thisMonth" } }, now);
  assert.equal(sql, `(delivered >= ${D.timestamp(new Date(2026, 10, 1))} AND delivered < ${D.timestamp(new Date(2026, 11, 1))})`);
  assert.match(D.timestamp(Date.UTC(2026, 0, 2, 3, 4, 5)), /^TIMESTAMP '2026-01-02 03:04:05'$/);
});

test("a field name that is not an identifier and an operator nobody knows are refused, not passed on", () => {
  assert.throws(() => D.ruleSql({ field: { name: "a; drop table x" }, operator: "equal", constraint: { value: 1 } }), /not a field name/);
  assert.throws(() => D.ruleSql({ field: { name: "a" }, operator: "resembles", constraint: { value: 1 } }), /not one this runtime knows/);
  assert.throws(() => D.literal("NaN-ish", "esriFieldTypeInteger"), /not a number/);
  assert.equal(D.field("Shape.STLength()"), "Shape.STLength()", "a geodatabase's shape measure is a field name");
  assert.throws(() => D.field("f(x)"), /not a field name/);
});

// ------------------------------------------------------------------------------------------------- queries

test("a statistic widget asks outStatistics, groupByFieldsForStatistics and orderByFields", () => {
  const serial = current().widgets.get("w-serial");
  const q = D.statisticQuery(serial.datasets[0], "1=1");
  assert.deepEqual(JSON.parse(q.outStatistics), [{ statisticType: "count", onStatisticField: "objectid", outStatisticFieldName: "value" }]);
  assert.equal(q.groupByFieldsForStatistics, "status");
  assert.equal(q.orderByFields, "value DESC");
  assert.equal(q.returnGeometry, "false");
});

test("a feature widget asks for its fields, its order and at most maxFeatures; a geometry filter is an envelope", () => {
  const list = current().widgets.get("w-list");
  const q = D.featureQuery(list.datasets[0], "1=1", { geometry: true, envelope: { xmin: 1, ymin: 2, xmax: 3, ymax: 4 } });
  assert.equal(q.outFields, "*");
  assert.equal(q.resultRecordCount, "25");
  assert.equal(q.orderByFields, "inspected DESC");
  assert.equal(q.geometryType, "esriGeometryEnvelope");
  assert.equal(JSON.parse(q.geometry).xmax, 3);
  const t = D.featureQuery(current().widgets.get("w-table").datasets[0], "x = 1");
  assert.equal(t.outFields, "kind,status,crew,cost,inspected");
  assert.equal(t.returnGeometry, "false");
});

test("each widget's plan: statistics, features, static numbers, and a data expression set aside", () => {
  const m = current();
  const kinds = id => D.plan(m.widgets.get(id)).map(p => `${p.dataset.name}:${p.kind}`);
  assert.deepEqual(kinds("w-indicator"), ["main:stat", "reference:stat"]);
  assert.deepEqual(kinds("w-gauge"), ["min:static", "max:static", "main:stat"]);
  assert.deepEqual(kinds("w-list"), ["main:features"]);
  assert.deepEqual(kinds("w-table"), ["main:features"]);
  assert.deepEqual(kinds("w-details"), ["main:features"]);
  assert.deepEqual(kinds("w-crews"), ["main:arcade"]);
  assert.deepEqual(kinds("sel-kind"), ["main:stat"]);
  assert.deepEqual(kinds("w-rich"), []);
});

test("client-side statistics answer rows shaped like the server's", () => {
  const rows = D.clientStatistics([{ attributes: { crew: "a", cost: 2 } }, { attributes: { crew: "a", cost: 4 } }, { attributes: { crew: "b", cost: 1 } }],
    { groupBy: ["crew"], statistics: [{ statisticType: "sum", onStatisticField: "cost", outStatisticFieldName: "value" }, { statisticType: "avg", onStatisticField: "cost", outStatisticFieldName: "mean" }] });
  assert.deepEqual(rows, [{ crew: "a", value: 6, mean: 3 }, { crew: "b", value: 1, mean: 1 }]);
});

// ------------------------------------------------------------------------------------------------- wiring

test("a category selection filters each target through the source's field, added to the target's own filter", () => {
  const m = current();
  const c = D.datasetCondition(m, "w-indicator", "main", { "sel-kind": { values: ["bench", "lamp"] } });
  assert.equal(c.where, "(status = 'open') AND (kind IN ('bench', 'lamp'))");
  assert.equal(c.waiting, null);
  const none = D.datasetCondition(m, "w-indicator", "main", {});
  assert.equal(none.where, "status = 'open'");
});

test("a classic fieldMap renames the field on the target; a single value is =, and a null is IS NULL", () => {
  const m = classic();
  assert.equal(D.datasetCondition(m, "c-bar", "main", { "c-sel": { values: ["North"] } }).where, "store = 'North'");
  assert.equal(D.datasetCondition(m, "c-bar", "main", { "c-sel": { values: ["North", null] } }).where, "(store = 'North' OR store IS NULL)");
});

test("a target that requires a selection waits, naming its source, until something is selected", () => {
  const m = current();
  const waiting = D.datasetCondition(m, "w-details", "main", {});
  assert.equal(waiting.waiting, "Latest inspections");
  const picked = D.datasetCondition(m, "w-details", "main", { "w-list": { objectIds: [7], idField: "objectid" } });
  assert.equal(picked.waiting, null);
  assert.equal(picked.where, "objectid IN (7)");
});

test("number and date selectors write ranges onto the field their fieldMap names", () => {
  const m = current();
  assert.equal(D.datasetCondition(m, "w-pie", "main", { "w-number": { min: 10, max: 250 } }).where, "cost BETWEEN 10 AND 250");
  assert.equal(D.datasetCondition(m, "w-pie", "main", { "w-number": { min: 10, max: "" } }).where, "cost >= 10");
  const at = Date.UTC(2026, 10, 1);
  assert.equal(D.datasetCondition(m, "w-serial", "main", { "w-date": { min: at, max: null, fieldType: "esriFieldTypeDate" } }).where,
    "inspected >= TIMESTAMP '2026-11-01 00:00:00'");
});

test("a selection in a chart filters a list; several sources on one target are joined with AND", () => {
  const m = current();
  const c = D.datasetCondition(m, "w-table", "main", { "sel-kind": { values: ["lamp"] }, "w-pie": { values: ["bench"] } });
  assert.equal(c.where, "(kind = 'bench') AND (kind = 'lamp')");
});

test("a geometry filter collects the selection's extent rather than a where clause", () => {
  const m = D.read({ widgets: [
    { id: "a", type: "listWidget", datasets: [{ name: "main", dataSource: { type: "itemDataSource", itemId: "x", layerId: 0 } }],
      events: [{ type: "selectionChanged", actions: [{ type: "filter", targets: [{ targetId: "b#main", by: "geometry" }] }] }] },
    { id: "b", type: "indicatorWidget", datasets: [{ name: "main", dataSource: { type: "itemDataSource", itemId: "y", layerId: 0 }, statisticDefinitions: [{ statisticType: "count", onStatisticField: "id", outStatisticFieldName: "value" }] }] }] });
  const c = D.datasetCondition(m, "b", "main", { a: { objectIds: [1, 2], extent: { xmin: 0, ymin: 0, xmax: 1, ymax: 1 } } });
  assert.equal(c.where, "1=1");
  assert.deepEqual(c.envelope, { xmin: 0, ymin: 0, xmax: 1, ymax: 1 });
});

test("a geometry filter sends the selected feature's own shape, as the app did; several points are one multipoint (D-503)", () => {
  const m = D.read({ widgets: [
    { id: "a", type: "listWidget", datasets: [{ name: "main", dataSource: { type: "itemDataSource", itemId: "x", layerId: 0 } }],
      events: [{ type: "selectionChanged", actions: [{ type: "filter", targets: [{ targetId: "b#main", by: "geometry" }] }] }] },
    { id: "b", type: "indicatorWidget", datasets: [{ name: "main", dataSource: { type: "itemDataSource", itemId: "y", layerId: 0 }, statisticDefinitions: [{ statisticType: "count", onStatisticField: "id", outStatisticFieldName: "COUNT_ID" }] }] }] });
  const one = D.datasetCondition(m, "b", "main", { a: { objectIds: [3], extent: { xmin: 32.8, ymin: 39.8, xmax: 32.8, ymax: 39.8 }, geometries: [{ x: 32.8, y: 39.8, spatialReference: { wkid: 4326 } }] } });
  assert.deepEqual(one.shape, { geometry: { x: 32.8, y: 39.8 }, geometryType: "esriGeometryPoint" });
  assert.deepEqual(D.spatialFilter(one.envelope, one.shape), { geometry: '{"x":32.8,"y":39.8,"spatialReference":{"wkid":4326}}', geometryType: "esriGeometryPoint", inSR: "4326", spatialRel: "esriSpatialRelIntersects" });
  assert.deepEqual(D.selectionShape([{ x: 1, y: 2 }, { x: 3, y: 4 }]), { geometry: { points: [[1, 2], [3, 4]] }, geometryType: "esriGeometryMultipoint" });
  const ring = { rings: [[[0, 0], [1, 0], [1, 1], [0, 0]]] };
  assert.equal(D.selectionShape([ring]).geometryType, "esriGeometryPolygon");
  assert.equal(D.selectionShape([ring, { paths: [[[0, 0], [1, 1]]] }]), null, "several lines or polygons fall back to their extent");
  const two = D.datasetCondition(m, "b", "main", { a: { objectIds: [1, 2], extent: { xmin: 0, ymin: 0, xmax: 1, ymax: 1 }, geometries: [ring, ring] } });
  assert.equal(two.shape, null);
  assert.equal(D.spatialFilter(two.envelope, two.shape).geometryType, "esriGeometryEnvelope");
  assert.deepEqual(D.spatialFilter(null, null), {});
});

test("a map layer target takes the filter on that layer", () => {
  assert.deepEqual(D.mapLayerConditions(current(), "w-map", { "sel-kind": { values: ["bench"] } }), { "insp-layer": "kind = 'bench'" });
});

test("the selection field is a chart's category, a selector's group-by, or a number selector's own", () => {
  const m = current();
  assert.equal(D.selectionField(m.widgets.get("w-serial")), "status");
  assert.equal(D.selectionField(m.widgets.get("sel-kind")), "kind");
  assert.equal(D.selectionField(m.widgets.get("w-number")), "value");
  assert.equal(D.selectionField(classic().widgets.get("c-bar")), "store");
});

// ------------------------------------------------------------------------------------------------- specs

test("a chart's spec is read from chartConfig in the current family and from graphs in the classic", () => {
  const s = D.chartSpec(current().widgets.get("w-serial"));
  assert.equal(s.categoryField, "status");
  assert.equal(s.valueField, "value");
  assert.equal(s.seriesColour, "rgba(31, 95, 168, 1)");
  const pie = D.chartSpec(current().widgets.get("w-pie"));
  assert.equal(pie.colours.get("lamp"), "rgba(146, 98, 13, 1)");
  assert.equal(pie.innerRadius, 45);
  assert.equal(pie.labelsAsPercentage, true);
  const c = D.chartSpec(classic().widgets.get("c-bar"));
  assert.equal(c.categoryField, "store");
  assert.equal(c.rotate, true);
  assert.equal(c.seriesColour, "#2f7a55");
  const points = D.chartPoints([{ attributes: { status: "open", value: 3 } }, { attributes: { status: null, value: 1 } }], s);
  assert.deepEqual(points.map(p => p.label), ["Open", "None"]);
});

test("an indicator fills its sections with formatted value, reference and percentage, and takes a threshold colour", () => {
  const ind = current().widgets.get("w-indicator");
  const spec = D.indicatorSpec(ind, { main: 12, reference: 48 }, D.prefixesOf(null), "en-US");
  assert.equal(spec.middle.html, "12");
  assert.equal(spec.top.html, "of 48");
  assert.equal(spec.bottom.html, "25% open");
  assert.equal(spec.middle.colour, "#a5342a");
  const low = D.indicatorSpec(ind, { main: 3, reference: 48 }, D.prefixesOf(null), "en-US");
  assert.equal(low.middle.colour, "#1f6f43");
});

test("a gauge reads static bounds, statistic bounds and the classic axis, and colours by threshold", () => {
  const g = D.gaugeSpec(current().widgets.get("w-gauge"), { min: 0, max: 10, main: 6 });
  assert.equal(g.fraction, 0.6);
  assert.equal(g.colour, "#a5342a", "a gauge takes the lowest threshold its value reaches, as ArcGIS does (D-535): 0, not 5");
  const c = D.gaugeSpec(classic().widgets.get("c-gauge"), { min: 0, max: 40, main: 15 });
  assert.equal(c.percent, true);
  assert.equal(c.shown, 0.375);
  assert.equal(c.colour, "#cc3333");
  assert.equal(c.startAngle, -120);
  const cur = D.read({ desktopView: { widgets: [{ id: "g", type: "gaugeWidget", chartConfig: { startAngle: -210, endAngle: 30, axes: [{ type: "chartAxis" }] } }] } });
  const cs = D.gaugeSpec(cur.widgets.get("g"), { main: 5 });
  assert.deepEqual([cs.startAngle, cs.endAngle], [-120, 120], "the current family's angles are measured from three o'clock");
});

test("a table's columns come from fieldInfos, else the dataset's fields", () => {
  assert.deepEqual(D.tableColumns(current().widgets.get("w-table")).map(c => c.label), ["Kind", "Status", "Crew", "Cost", "Inspected"]);
  const bare = D.read({ widgets: [{ id: "t", type: "tableWidget", datasets: [{ name: "main", dataSource: { type: "itemDataSource", itemId: "x", layerId: 0 }, groupByFields: ["kind"], statisticDefinitions: [{ statisticType: "count", onStatisticField: "id", outStatisticFieldName: "n" }] }] }] });
  assert.deepEqual(D.tableColumns(bare.widgets.get("t")).map(c => c.name), ["kind", "n"]);
});

// ------------------------------------------------------------------------------------------------- numbers

test("numbers are formatted with the widget's own Intl arguments, prefixes and affixes", () => {
  const p = D.prefixesOf(current().raw.numberPrefixOverrides);
  assert.equal(D.formatNumber(12345, { prefix: true, maximumFractionDigits: 1 }, p, "en-US"), "12.3k");
  assert.equal(D.formatNumber(2500000, { prefix: true, maximumFractionDigits: 2 }, p, "en-US"), "2.5M");
  assert.equal(D.formatNumber(999, { prefix: true }, p, "en-US"), "999");
  assert.equal(D.formatNumber(0.256, { style: "percent", maximumFractionDigits: 1 }, p, "en-US"), "25.6%");
  assert.equal(D.formatNumber(1234.5, { useGrouping: false, minimumFractionDigits: 2, maximumFractionDigits: 2 }, p, "en-US"), "1234.50");
  assert.equal(D.formatNumber(1234.5, { useGrouping: true, maximumFractionDigits: 0, valuePrefix: "≈", valueSuffix: " ₺" }, p, "en-US"), "≈1,235 ₺");
  assert.equal(D.formatNumber(1234.5, { maximumFractionDigits: 1 }, p, "tr-TR"), "1.234,5");
  assert.equal(D.formatNumber(null, {}, p), "");
  assert.equal(D.formatNumber(5, { minimumFractionDigits: 4, maximumFractionDigits: 1 }, p, "en-US"), "5.0", "a minimum above the maximum is clamped");
});

test("the default prefixes are those the observed items enable: none below the base", () => {
  const p = D.prefixesOf(null);
  assert.equal(D.formatNumber(0.004, { prefix: true, maximumFractionDigits: 3 }, p, "en-US"), "0.004");
  assert.equal(D.formatNumber(3e9, { prefix: true }, p, "en-US"), "3G");
});

// ------------------------------------------------------------------------------------------------- HTML

test("rich text keeps formatting and loses scripts, handlers, frames and script addresses", () => {
  const rich = current().widgets.get("w-rich").raw.text;
  const clean = D.sanitizeHtml(rich);
  assert.doesNotMatch(clean, /script|onerror|alert/i);
  assert.match(clean, /<h3>About this dashboard<\/h3>/);
  assert.match(clean, /<p style="color: #566275">/);
  assert.match(clean, /<a href="https:\/\/example.org\/parks">parks team<\/a>/);
  assert.equal(D.sanitizeHtml('<a href="javascript:alert(1)">x</a>'), "<a>x</a>");
  assert.equal(D.sanitizeHtml('<a href=" jav&#x09;ascript:x">x</a>').includes("javascript"), false);
  assert.equal(D.sanitizeHtml('<iframe src="https://x"></iframe>ok'), "ok");
  assert.equal(D.sanitizeHtml('<p style="background:url(x)">t</p>'), "<p>t</p>");
  assert.equal(D.sanitizeHtml('<img src="data:image/png;base64,AA">'), "<img>");
  assert.equal(D.sanitizeHtml("a < b > c"), "a &lt; b &gt; c");
  assert.equal(D.sanitizeHtml('<a href="https://x" target="_top">x</a>'), '<a href="https://x" target="_blank" rel="noopener noreferrer">x</a>');
});

test("a template is filled with escaped values, so a value cannot open a tag", () => {
  const out = D.fillTemplate("<p><b>{kind}</b> {missing}</p>", { kind: "<img src=x onerror=alert(1)>" });
  assert.equal(out, "<p><b>&lt;img src=x onerror=alert(1)&gt;</b> {missing}</p>");
  assert.equal(D.fillTemplate('<a href="{url}">go</a>', { url: "javascript:alert(1)" }), "<a>go</a>");
});

// ------------------------------------------------------------------------------------------------- the designer

test("a blank dashboard is the current family and reads back as one", () => {
  const raw = D.blankDashboard("New", { random: () => 0.5 });
  const m = D.read(raw);
  assert.equal(m.family, "current");
  assert.equal(m.header.title, "New");
  assert.equal(raw.desktopView.layout.type, "dockingLayout");
});

test("adding beside, removing, moving and resizing keep the layout a tree whose fractions sum to 1", () => {
  const raw = D.blankDashboard("Edit", { random: () => 0.1 });
  const w = id => ({ id, type: "richTextWidget", name: id, text: id });
  D.addWidget(raw, w("a"));
  D.addWidget(raw, w("b"));
  D.addWidget(raw, w("c"), "b", "below");
  let m = D.read(raw);
  assert.deepEqual(D.layoutIds(m.layout), ["a", "b", "c"]);
  assert.equal(m.layout.children[1].kind, "stack");
  assert.equal(m.layout.children[1].dir, "row");
  const sum = node => node.children.reduce((t, c) => t + (node.dir === "row" ? c.height : c.width), 0);
  assert.ok(Math.abs(sum(m.layout) - 1) < 1e-9);

  assert.equal(D.resizeWidget(raw, "a", 0.2), true);
  m = D.read(raw);
  assert.ok(Math.abs(m.layout.children[0].width - 0.7) < 1e-9);
  assert.ok(Math.abs(sum(m.layout) - 1) < 1e-9);

  assert.equal(D.moveWidget(raw, "c", -1), true);
  assert.deepEqual(D.layoutIds(D.read(raw).layout), ["a", "c", "b"]);

  D.removeWidget(raw, "c");
  m = D.read(raw);
  assert.deepEqual(D.layoutIds(m.layout), ["a", "b"]);
  assert.equal(m.layout.children[1].kind, "item", "a stack left with one child collapses into it");
  assert.equal(raw.desktopView.widgets.length, 2);
});

test("removing a widget removes the actions that target it", () => {
  const raw = fixture("dashboard-current.json");
  D.removeWidget(raw, "w-table");
  const m = D.read(raw);
  const targets = [...m.widgets.values()].flatMap(w => w.events.flatMap(e => e.actions.flatMap(a => a.targets.map(t => t.widgetId))));
  assert.ok(!targets.includes("w-table"));
  assert.ok(!D.layoutIds(m.layout).includes("w-table"));
});

test("an edit keeps what the reader does not understand", () => {
  const raw = fixture("dashboard-current.json");
  raw.desktopView.widgets[0].somethingNew = { kept: true };
  D.addWidget(raw, { id: "z", type: "richTextWidget", text: "" }, "w-map", "right");
  assert.deepEqual(raw.desktopView.widgets[0].somethingNew, { kept: true });
  assert.equal(raw.desktopView.settings.allowReset, false);
});

// ------------------------------------------------------------------------------------------------- Arcade

test("a formatting expression runs in Studio's own Arcade interpreter and answers plain JSON", () => {
  const Arcade = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "arcade.js"));
  const out = D.runFormatting(Arcade,
    "return { textColor: IIf($datapoint.value > 10, '#a5342a', '#1f6f43'), middleText: Text($datapoint.value, '#,###'), attributes: { share: Round($datapoint.value / $reference.value * 100) } }",
    { $datapoint: { value: 1234 }, $reference: { value: 2468 } });
  assert.deepEqual(out, { textColor: "#a5342a", middleText: "1,234", attributes: { share: 50 } });
  assert.equal(D.formattingScript({ raw: { arcadeEnabled: false, expression: "return 1" } }), null);
  assert.equal(D.formattingScript({ raw: { arcadeEnabled: true, expression: "return 1" } }), "return 1");
  assert.throws(() => D.runFormatting(Arcade, "return FeatureSetByPortalItem(Portal('x'), 'y', 0)", {}), /not built/);
});

// ------------------------------------------------------------------------------------------------- what a reader is told (UX review 2026-11-24)

test("a closed selector's summary names one or two values and counts more", () => {
  assert.equal(D.selectionSummary([], 4), "All");
  assert.equal(D.selectionSummary(["bench"], 4), "bench");
  assert.equal(D.selectionSummary(["bench", "lamp"], 4), "bench, lamp");
  assert.equal(D.selectionSummary(["a", "b", "c"], 7), "3 of 7");
});

test("a widget knows which selections filter it, in a few words", () => {
  const m = current();
  assert.deepEqual(D.activeFilters(m, "w-indicator", {}), []);
  const f = D.activeFilters(m, "w-table", { "sel-kind": { values: ["bench", "lamp"] }, "w-pie": { values: ["bench"] } });
  assert.deepEqual(f.map(x => `${x.source}: ${x.text}`).sort(), ["By kind: bench", "Kind: bench, lamp"]);
  assert.deepEqual(D.activeFilters(m, "w-map", { "sel-kind": { values: ["lamp"] } }).map(x => x.text), ["lamp"]);
  assert.equal(D.selectionText({ min: 10, max: 250 }), "10 – 250");
  assert.equal(D.selectionText({ min: "", max: 5 }), "up to 5");
  assert.equal(D.selectionText({ objectIds: [3] }), "1 feature");
  assert.equal(D.selectionText({ values: ["x"] }, { x: "Ex" }), "Ex");
});

test("axis ticks start at zero and step roundly", () => {
  assert.deepEqual(D.ticks(0, 18), [0, 5, 10, 15, 20]);
  assert.deepEqual(D.ticks(0, 1), [0, 0.25, 0.5, 0.75, 1]);
  assert.deepEqual(D.ticks(0, 0), [0, 0.25, 0.5, 0.75, 1]);
  assert.deepEqual(D.ticks(-30, 70), [-50, -25, 0, 25, 50, 75]);
  assert.ok(D.ticks(-30, 70).includes(0));
  assert.deepEqual(D.ticks(3, 9709).slice(0, 2), [0, 2500]);
});

test("category labels are thinned so they do not overlap", () => {
  assert.equal(D.labelStep(3, 300, 6), 1);
  assert.equal(D.labelStep(12, 300, 12), 4);
  assert.equal(D.labelStep(1, 50, 30), 1);
});

test("a new chart is grouped by a field a bar per value can show", () => {
  assert.equal(D.chooseGroupField([{ name: "name", distinct: 48 }, { name: "one", distinct: 1 }, { name: "status", distinct: 3 }]), "status");
  assert.equal(D.chooseGroupField([{ name: "name", distinct: 48 }]), null);
});

test("an authored colour too faint for the background falls back", () => {
  assert.ok(Math.abs(D.contrast("#ffffff", "#000000") - 21) < 1e-9);
  assert.ok(D.contrast("#a5342a", "#0f1828") < 3);
  assert.equal(D.readableColour("#a5342a", "#0f1828", "var(--ink)"), "var(--ink)");
  assert.equal(D.readableColour("#a5342a", "#ffffff", "var(--ink)"), "#a5342a");
  assert.equal(D.readableColour("var(--c1)", "#ffffff", "x"), "var(--c1)", "a colour it cannot read is left alone");
  assert.deepEqual(D.rgbOf("rgba(31, 95, 168, 1)"), [31, 95, 168]);
  assert.deepEqual(D.rgbOf("#abc"), [170, 187, 204]);
});

// ------------------------------------------------------------------------------------------------- the second design review

/** A container and its options, with just what roving() touches. */
function fakeList(n, selected = -1) {
  const container = {
    added: 0,
    addEventListener() { this.added++; },
    contains: el => options.includes(el),
    querySelectorAll: () => options,
  };
  const options = Array.from({ length: n }, (_, i) => ({
    i, tabIndex: null, tagName: "LI", focused: false, on: i === selected,
    closest() { return this; }, focus() { this.focused = true; },
  }));
  return { container, options };
}

test("drawing a list again and again leaves one click handler, so one click chooses once", () => {
  const { container, options } = fakeList(3);
  let chosen = 0;
  for (let draw = 0; draw < 5; draw++) D.roving(container, "li", () => chosen++, el => el.on);
  container.onclick({ target: options[1] });
  assert.equal(chosen, 1);
  assert.equal(container.added, 0, "no listener is added to the container that outlives the drawings");
  for (let click = 0; click < 4; click++) container.onclick({ target: options[0] });
  assert.equal(chosen, 5, "four more clicks, four more choices — not 4, 8, 16, 32");
});

test("the chosen option holds the one tab stop, arrows move it, and a click can be taken first", () => {
  const { container, options } = fakeList(3, 2);
  let sorted = 0, chosen = 0;
  D.roving(container, "li", () => chosen++, el => el.on, e => (e.sort ? (sorted++, true) : false));
  assert.deepEqual(options.map(o => o.tabIndex), [-1, -1, 0]);
  container.onkeydown({ key: "Home", target: options[2], preventDefault() {} });
  assert.deepEqual(options.map(o => o.tabIndex), [0, -1, -1]);
  assert.ok(options[0].focused);
  container.onkeydown({ key: "Enter", target: options[0], preventDefault() {} });
  container.onclick({ target: options[1], sort: true });
  assert.equal(chosen, 1);
  assert.equal(sorted, 1);
});

test("counts step by whole numbers", () => {
  assert.deepEqual(D.ticks(0, 10, 4, true), [0, 5, 10]);
  assert.deepEqual(D.ticks(0, 1, 4, true), [0, 1]);
  assert.deepEqual(D.ticks(0, 7, 4, true), [0, 2, 4, 6, 8]);
});

test("a field every feature holds alone is not chosen to group by, however few features there are", () => {
  assert.equal(D.chooseGroupField([{ name: "name", distinct: 8, largest: 1 }, { name: "kind", distinct: 3, largest: 4 }]), "kind");
  assert.equal(D.chooseGroupField([{ name: "name", distinct: 8, largest: 1 }]), null);
});

// ------------------------------------------------------------------------------------------------- the 4.33.0 shapes

test("the observed number selector is numericSelectorWidget: a header selector, read with its fixed limits and defaults", () => {
  const m = observed();
  assert.ok(m.header.selectors.includes("s-cap"));
  const w = m.widgets.get("s-cap");
  assert.equal(w.drawn, true);
  assert.ok(D.isNumberSelector(w.type) && D.isNumberSelector("numberSelectorWidget"));
  const spec = D.numberSelectorSpec(w.raw);
  assert.deepEqual([spec.range, spec.display, spec.min, spec.max, spec.step, spec.first, spec.second], [true, "slider", 0, 200, 5, 10, 90]);
  assert.deepEqual(D.numberDefault(spec), { min: 10, max: 90 }, "the app filters with the defaults at once");
  assert.deepEqual(D.numberSelection(spec, 20, 40), { min: 20, max: 40 }, "a range is BETWEEN whatever its operator says");
});

test("a single-value number selector takes its operator, and the inferred shape is still read", () => {
  const single = D.numberSelectorSpec({ selectionType: "single", operator: "greater_or_equal", constraint: { type: "none" }, firstDefault: 7 });
  assert.deepEqual(D.numberDefault(single), { min: 7, max: "" });
  assert.deepEqual(D.numberSelection({ ...single, operator: "less" }, 3), { min: "", max: 3 });
  assert.deepEqual(D.numberSelection({ ...single, operator: "equal" }, 3), { min: 3, max: 3 });
  const old = D.numberSelectorSpec({ selection: { type: "range", operator: "between", min: 0, max: 500, step: 10 } });
  assert.deepEqual([old.range, old.min, old.max, old.step, old.display], [true, 0, 500, 10, "spinner"]);
  assert.equal(D.numberDefault(old), null);
});

test("a table's columns come from columnSettings first, then dataSettings, for features and for grouped values", () => {
  const m = observed();
  assert.deepEqual(D.tableColumns(m.widgets.get("w-tab")).map(c => [c.name, c.label, c.align]), [["site", "Site", "left"], ["capacity", "Capacity", "right"]]);
  const noSettings = D.read({ widgets: [{ id: "t", type: "tableWidget", dataSettings: { type: "features", valueFields: ["a", "b"] }, datasets: [] }] });
  assert.deepEqual(D.tableColumns(noSettings.widgets.get("t"), [{ name: "a", alias: "Alpha" }]).map(c => c.label), ["Alpha", "b"]);
  assert.deepEqual(D.tableColumns(m.widgets.get("w-grouped")).map(c => c.name), ["kind"]);
});

test("the gauge takes its colours from chartConfig's guides named value and background", () => {
  const g = D.gaugeSpec(observed().widgets.get("w-gauge"), { min: 0, max: 100, main: 6 });
  assert.equal(g.fraction, 0.06);
  assert.ok(g.colour && g.track, "both guides are read");
  assert.notEqual(g.colour, g.track);
  assert.deepEqual([g.startAngle, g.endAngle], [-120, 120]);
});

test("placeholders by kind: {calculated/…} in an indicator, {field/…} in a list, {item/…} and {app/…} from the item", () => {
  const ind = D.indicatorSpec(observed().widgets.get("w-ind"), { main: 6, reference: 24 }, D.prefixesOf(null), "en-US");
  assert.equal(ind.middle.html, "6");
  assert.equal(ind.bottom.html, "of 24 sites");
  const list = observed().widgets.get("w-list");
  assert.equal(D.fillTemplate(list.raw.text, { site: "Site 01", kind: "Park" }), "<p>Site 01 — Park</p>");
  const ctx = D.itemContext({ title: "Sites <today>", created: Date.UTC(2026, 0, 2) }, "en-US", "UTC");
  assert.equal(D.fillTemplate(observed().widgets.get("w-rich").raw.text, {}, undefined, ctx), "<p>Sites, <strong>counted</strong>, for Sites &lt;today&gt;.</p>");
  assert.equal(D.fillTemplate("{app/locale} {item/unknown} {field/missing}", {}, undefined, ctx), "en-US {item/unknown} {field/missing}");
  assert.equal(D.fillTemplate("{site}", { site: "x" }), "x", "the plain spelling is still read");
});

test("a dataset over a data expression is keyed by its arcadeItem, which the item lists with its script", () => {
  const m = observed();
  const id = "a1b2c3d4-0000-4000-8000-00000000beef";
  assert.ok(m.arcadeItems.has(id));
  assert.match(m.arcadeItems.get(id).script, /GroupBy/);
  assert.equal(m.widgets.get("w-expr").drawn, true);
});

test("an indicator's colour thresholds become a formatting script ArcGIS draws, returning every line (D-501)", () => {
  const A = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "arcade.js"));
  const script = D.thresholdScript("COUNT_OBJECTID", [{ threshold: 20, color: "#1f5fa8" }, { threshold: 10, color: "#b8422e" }, { threshold: "x", color: "#000000" }], { top: "Sites", bottom: 'of "all"' });
  assert.ok(D.isThresholdScript(script));
  assert.equal(D.isThresholdScript("return {}"), false);
  const run = v => D.runFormatting(A, script, { $datapoint: { COUNT_OBJECTID: v } });
  assert.deepEqual(run(5), { topText: "Sites", middleText: "5", middleTextColor: null, bottomText: 'of "all"' });
  assert.equal(run(15).middleTextColor, "#b8422e");
  assert.equal(run(24).middleTextColor, "#1f5fa8", "the highest threshold reached wins, as thresholdColour does");
  assert.equal(run(1234.5).middleText, "1,234.5");
  assert.equal(D.thresholdColour(24, [{ threshold: 20, color: "#1f5fa8" }, { threshold: 10, color: "#b8422e" }]), "#1f5fa8");
});

// ------------------------------------------------------------------------------------------------- UX rework, 2026-12-09

test("colour bands: each above the one before, a number or an error, a faint colour warned with its ratio", () => {
  const out = D.checkBands([{ text: "20" }, { text: "20" }, { text: "", bad: true }], ["#b8422e", "#2f7a55", "#000000"]);
  assert.equal(out[0].error, "");
  assert.equal(out[1].error, "Must be above 20, the row before.");
  assert.equal(out[2].error, "Enter a number.", "a box the browser could not read is an error, not empty");
  const gap = D.checkBands([{ text: "5" }, { text: "" }, { text: "3" }], ["#b8422e", "#000000", "#2f7a55"]);
  assert.equal(gap[2].error, "Must be above 5, the row before.", "an empty band is skipped, the one before it counts");
  const faint = D.checkBands([{ text: "1" }], ["#ffff00"]);
  assert.match(faint[0].warning, /1\.1:1 on the light card/);
  assert.equal(faint[0].error, "", "a faint colour warns, it does not block");
  assert.match(D.checkBands([{ text: "1" }], ["#0f1828"])[0].warning, /on the dark card/);
});

test("the number selector's settings are checked: lowest below highest, a step above 0, defaults inside", () => {
  const t = text => ({ text });
  assert.deepEqual(D.checkNumberSelector({ min: t("0"), max: t("200"), step: t("5"), first: t("10"), second: t("90") }), { min: "", max: "", step: "", first: "", second: "" });
  const bad = D.checkNumberSelector({ min: t("10"), max: t("10"), step: t("0"), first: t("500"), second: t("5") });
  assert.equal(bad.max, "Must be above the lowest, 10.");
  assert.equal(bad.step, "Must be above 0.");
  assert.equal(bad.first, "Must be at most the highest, 10.");
  assert.equal(bad.second, "Must be at least the lowest, 10.");
  assert.equal(D.checkNumberSelector({ first: t("8"), second: t("4") }).second, "Must not be below where it starts from, 8.");
  assert.equal(D.checkNumberSelector({ step: { text: "", bad: true } }).step, "Enter a number.");
});

test("a committed end of a range is held inside the range and the other end", () => {
  const spec = { min: 0, max: 200 };
  assert.equal(D.clampEnd(500, "max", spec, 10), 200);
  assert.equal(D.clampEnd(5, "max", spec, 10), 10);
  assert.equal(D.clampEnd(80, "min", spec, 50), 50);
  assert.equal(D.clampEnd(-3, "v", spec, ""), 0);
  assert.equal(D.clampEnd("", "min", spec, 50), "");
});

test("one selected feature is named by its label, and a geometry filter says it is one", () => {
  assert.equal(D.selectionText({ objectIds: [3], label: "Site 03" }), "Site 03");
  assert.equal(D.selectionText({ objectIds: [3, 4], label: "Site 03" }), "2 features");
  const m = D.read({ widgets: [
    { id: "a", type: "listWidget", datasets: [{ name: "main", dataSource: { type: "itemDataSource", itemId: "x", layerId: 0 } }],
      events: [{ type: "selectionChanged", actions: [{ type: "filter", targets: [{ targetId: "b#main", by: "geometry" }] }] }] },
    { id: "b", type: "indicatorWidget", datasets: [{ name: "main", dataSource: { type: "itemDataSource", itemId: "y", layerId: 0 } }] }] });
  const f = D.activeFilters(m, "b", { a: { objectIds: [3], label: "Site 03" } });
  assert.deepEqual(f.map(x => [x.text, x.by]), [["Site 03", "geometry"]]);
});

test("a range's formatter is told the field the selection filters, as the target names it", () => {
  const m = current();
  const seen = [];
  const f = D.activeFilters(m, "w-pie", { "w-number": { min: 1970, max: 2000 } },
    { format: (v, end, name) => { seen.push([end, name]); return name === "cost" ? `<${v}>` : String(v); } });
  assert.deepEqual(f.filter(x => x.sourceId === "w-number").map(x => x.text), ["<1970> – <2000>"]);
  assert.deepEqual(seen, [["min", "cost"], ["max", "cost"]]);
});

test("a field holds years when its name or alias says year, so its whole numbers are not grouped", () => {
  assert.equal(D.isYearField({ name: "YEAR_BUILT" }), true);
  assert.equal(D.isYearField({ name: "built", alias: "Year built" }), true);
  assert.equal(D.isYearField({ name: "YearBuilt" }), true);
  assert.equal(D.isYearField({ name: "built", label: "Year it was built" }), true);
  assert.equal(D.isYearField({ name: "population", alias: "Population" }), false);
  assert.equal(D.isYearField(null), false);
  assert.equal(D.formatNumber(1970, { useGrouping: false }, undefined, "en-US"), "1970");
  assert.equal(D.formatNumber(1970, {}, undefined, "en-US"), "1,970");
});

test("a measurement said in a unit: metric and imperial pick the size, a named unit is kept", () => {
  assert.equal(D.measureText("length", 850, "metric", "en-US"), "850 m");
  assert.equal(D.measureText("length", 12345, "metric", "en-US"), "12.35 km");
  assert.equal(D.measureText("length", 1000, "imperial", "en-US"), "3,281 ft");
  assert.equal(D.measureText("length", 16093.44, "imperial", "en-US"), "10.00 mi");
  assert.equal(D.measureText("length", 1609.344, "miles", "en-US"), "1.00 mi");
  assert.equal(D.measureText("length", 1200, "us-feet", "en-US"), "3,937 US ft");
  assert.equal(D.measureText("area", 40468.564224, "acres", "en-US"), "10.00 ac");
  assert.equal(D.measureText("area", 2e6, "metric", "en-US"), "2.00 km²");
  assert.equal(D.measureText("area", 5000, "metric", "en-US"), "5,000 m²");
  assert.equal(D.measureText("area", 20000, "hectares", "en-US"), "2.00 ha");
  assert.equal(D.measureText("area", 300, "nonsense", "en-US"), "300 m²");
  assert.equal(D.measureText("area", 1234567.8, "square-kilometers", "en-US"), "1.23 km²");
  // A square unit in the language's own letters where Intl has a narrow symbol for its length (ADR-361, old minors).
  assert.equal(D.measureText("area", 2.5e6, "square-kilometers", "ar"), "2.50 كم²");
  assert.equal(D.measureText("area", 250, "metric", "ar"), "250 م²");
  assert.equal(D.measureText("area", 250, "metric", "tr"), "250 m²");
});

test("a page of another site is framed only where the list names that site", () => {
  const here = "https://maps.example.org/studio/dashboard.html", list = ["https://video.example.com", "https://*.city.gov", "https://box.example.com:8443"];
  const may = url => D.siteAllowed(list, url, here);
  assert.equal(may("/studio/story.html?id=1"), true);
  assert.equal(may("https://video.example.com/watch"), true);
  assert.equal(may("https://a.b.city.gov/x"), true);
  assert.equal(may("https://city.gov/x"), false);
  assert.equal(may("https://notcity.gov/x"), false);
  assert.equal(may("https://box.example.com/x"), false);
  assert.equal(may("https://box.example.com:8443/x"), true);
  assert.equal(may("http://video.example.com/watch"), false);
  assert.equal(may("https://video.example.com.evil.org/"), false);
  assert.equal(may("javascript:alert(1)"), false);
});

test("two documents that say the same are the same, whatever order their keys came in", () => {
  assert.ok(D.same({ a: 1, b: [1, { c: null }], d: undefined }, { b: [1, { c: null }], a: 1 }));
  assert.ok(!D.same({ a: 1 }, { a: 1, b: 2 }));
  assert.ok(!D.same([1, 2], [2, 1]));
  assert.ok(!D.same({ a: [] }, { a: {} }));
  assert.ok(!D.same({ a: "x" }, { a: "y" }));
  assert.ok(!D.same(null, {}));
});
