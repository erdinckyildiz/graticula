// Studio's Experience Builder runtime, the part with no page in it (ADR-361). Shapes as docs/research/web-experience-format.md
// describes them, written by hand; no value is copied from an Esri template or a portal item.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const X = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "experience-core.js"));

test("a size with no layout of its own takes the next larger one's, then the main size's", () => {
  assert.equal(X.layoutFor({ LARGE: "a", MEDIUM: "b", SMALL: "c" }, "SMALL"), "c");
  assert.equal(X.layoutFor({ LARGE: "a", MEDIUM: "b" }, "SMALL"), "b");
  assert.equal(X.layoutFor({ LARGE: "a" }, "MEDIUM"), "a");
  assert.equal(X.layoutFor({ SMALL: "c" }, "LARGE", "SMALL"), "c");
  assert.equal(X.layoutFor(null, "LARGE"), null);
});

test("the window's width chooses the size", () => {
  assert.equal(X.sizeFor(390), "SMALL");
  assert.equal(X.sizeFor(900), "MEDIUM");
  assert.equal(X.sizeFor(1440), "LARGE");
});

test("pages are read in pageStructure's order, pages under a page after it, and the default page is home", () => {
  const m = X.read({
    pages: { a: { id: "a" }, b: { id: "b", isDefault: true }, c: { id: "c" }, d: { id: "d", isVisible: false } },
    pageStructure: [{ b: [{ c: [] }] }, { a: [] }],
  });
  assert.deepEqual(m.pageOrder, ["b", "c", "a", "d"]);
  assert.equal(m.home, "b");
  assert.deepEqual(X.visiblePages(m), ["b", "c", "a"]);
});

test("a layout's elements come in its order, the forgotten ones after, and an empty pending slot is left out", () => {
  const els = X.elements({ order: ["2", "0"], content: { 0: { widgetId: "w0" }, 1: { widgetId: "w1" }, 2: { widgetId: "w2" }, 3: { isPending: true } } });
  assert.deepEqual(els.map(e => e.widgetId), ["w2", "w0", "w1"]);
});

test("a FIXED element is held by the edges autoProps names, and keeps its size on a free axis", () => {
  const leftTop = X.fixedStyle({ bbox: { left: "10%", top: "5%", width: "30%", height: "20%", right: "60%", bottom: "75%" } });
  assert.deepEqual(leftTop, { position: "absolute", left: "10%", top: "5%", width: "30%", height: "20%" });
  const rightBottom = X.fixedStyle({ bbox: { right: "2%", bottom: "3%", width: "100px", height: "40px" }, setting: { autoProps: { right: true, bottom: true } } });
  assert.deepEqual(rightBottom, { position: "absolute", right: "2%", bottom: "3%", width: "100px", height: "40px" });
  const stretched = X.fixedStyle({ bbox: { left: "0%", right: "0%", top: "0%", height: "50%" }, setting: { autoProps: { left: true, right: true, top: true } } });
  assert.deepEqual(stretched, { position: "absolute", left: "0%", right: "0%", top: "0%", height: "50%" });
});

test("a ROW element spans the row's twelve columns from its left, never past the end", () => {
  assert.deepEqual(X.rowStyle({ bbox: { left: 0, width: 9, height: "400px" } }), { gridColumn: "1 / span 9", height: "400px" });
  assert.deepEqual(X.rowStyle({ bbox: { left: 10, width: 6 } }), { gridColumn: "11 / span 2" });
  assert.deepEqual(X.rowStyle({ bbox: { left: 3, width: 3 }, setting: { heightMode: "fit" } }), { gridColumn: "4 / span 3", alignSelf: "stretch" });
});

test("lengths, padding and space are read in each of the shapes the format writes them", () => {
  assert.equal(X.length(311), "311px");
  assert.equal(X.length("22.4%"), "22.4%");
  assert.equal(X.length("calc(1px)"), null);
  assert.equal(X.padding({ number: [5, 10, 5, 10], unit: "px" }), "5px 10px 5px 10px");
  assert.equal(X.space(10), "10px");
  assert.equal(X.space({ distance: 20, unit: "px" }), "20px");
});

test("a phone reads a FIXED layout top to bottom, then left to right, a bottom-held element by where it ends up", () => {
  const order = X.stacked({ content: {
    a: { widgetId: "map", bbox: { left: "0%", top: "0%", width: "60%", height: "60%" } },
    b: { widgetId: "side", bbox: { left: "62%", top: "0%", width: "36%", height: "100%" } },
    c: { widgetId: "table", bbox: { left: "0%", bottom: "0%", width: "60%", height: "38%" }, setting: { autoProps: { left: true, bottom: true } } },
  }, order: ["c", "b", "a"] });
  // The table under the map stays under it; the side column follows (UX review 2).
  assert.deepEqual(order.map(e => e.widgetId), ["map", "table", "side"]);
  assert.equal(order[0].stackHeight, "max(120px, 60vh)");
  const banded = X.stacked({ content: {
    head: { widgetId: "title", bbox: { left: "0%", top: "0%", width: "100%", height: "10%" } },
    a: { widgetId: "map", bbox: { left: "0%", top: "11%", width: "60%", height: "50%" } },
    b: { widgetId: "side", bbox: { left: "62%", top: "11%", width: "38%", height: "78%" } },
    c: { widgetId: "table", bbox: { left: "0%", top: "63%", width: "60%", height: "26%" } },
    foot: { widgetId: "note", bbox: { left: "0%", top: "90%", width: "100%", height: "10%" } },
  } }, { title: { uri: "widgets/common/text/" }, side: { uri: "widgets/common/filter/" } });
  assert.deepEqual(banded.map(e => e.widgetId), ["title", "map", "table", "side", "note"]);
  assert.equal(banded[0].stackHeight, "auto", "text is as tall as it is");
  assert.equal(banded[3].stackHeight, "auto", "a filter is as tall as its switches");
  assert.equal(banded[1].stackHeight, "max(120px, 50vh)");
});

test("experience.html gives a colour to every theme variable the templates use", () => {
  const fs = require("node:fs");
  const page = fs.readFileSync(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "experience.html"), "utf8");
  for (const name of X.THEME_NAMES) assert.match(page, new RegExp(`--${name}:`), name);
  for (const name of ["dark-800", "light-400", "secondary-100", "ref-palette-neutral-200", "sys-color-primary-dark"]) assert.ok(X.THEME_NAMES.includes(name), name);
});

const MODEL = X.read({
  pages: { p: { id: "p", layout: { LARGE: "l" } } },
  dataSources: {
    ds1: { id: "ds1", type: "WEB_MAP", itemId: "map0001" },
    fl: { id: "fl", type: "FEATURE_LAYER", itemId: "item0002", layerId: 3 },
  },
  widgets: {
    m: { id: "m", uri: "widgets/arcgis/arcgis-map/", config: { toolConfig: { canZoom: true, canSearch: true } }, useDataSources: [{ dataSourceId: "ds1" }] },
    tb: { id: "tb", uri: "widgets/common/table/", config: { layersConfig: [{ useDataSource: { dataSourceId: "ds1-op-7", rootDataSourceId: "ds1" },
      tableFields: [{ name: "a", alias: "A" }, { name: "b", visible: false }] }] } },
    ch: { id: "ch", uri: "widgets/common/chart/", useDataSources: [{ dataSourceId: "fl" }], config: { webChart: {
      dataSource: { query: { groupByFieldsForStatistics: ["kind"], outStatistics: [{ statisticType: "count", onStatisticField: "oid", outStatisticFieldName: "n" }] } },
      series: [{ type: "pieSeries", x: "kind", y: "n" }] } } },
    lg: { id: "lg", uri: "widgets/arcgis/legend/", useMapWidgetIds: ["m"], config: {} },
    bm: { id: "bm", uri: "widgets/arcgis/bookmark/", useMapWidgetIds: ["m"], config: { bookmarks: [{ name: "One", extent: { xmin: 0, ymin: 0, xmax: 1, ymax: 1 } }] } },
    tx: { id: "tx", uri: "widgets/common/text/", config: { text: "<p>hi</p>" } },
    bg: { id: "bg", uri: "widgets/arcgis/basemap-gallery/", useMapWidgetIds: ["m"], config: { basemapsType: "ORGANIZATION" } },
  },
});

test("a layer of a web map is named as the dashboard runtime names one, and so is a feature layer item", () => {
  assert.deepEqual(X.layerSource(MODEL, { dataSourceId: "ds1-op-7" }), { type: "layerDataSource", itemId: "map0001", layerId: "op-7" });
  assert.deepEqual(X.layerSource(MODEL, { dataSourceId: "fl" }), { type: "itemDataSource", itemId: "item0002", layerId: 3 });
  assert.equal(X.layerSource(MODEL, { dataSourceId: "nowhere-1" }), null);
  // Step 93: a web scene's layer, read as a web map's is.
  const SC = { ...MODEL, dataSources: { ...MODEL.dataSources, sc: { id: "sc", type: "WEB_SCENE", itemId: "scene01" } } };
  assert.deepEqual(X.layerSource(SC, { dataSourceId: "sc-obs" }), { type: "layerDataSource", itemId: "scene01", layerId: "obs" });
  // Step 93 part three: the maps that show that scene, where a Query outlines on it; a web map's layer has none.
  const SM = { ...SC, widgets: { ...SC.widgets, sm: { id: "sm", uri: "widgets/arcgis/arcgis-map/", useDataSources: [{ dataSourceId: "sc" }] } } };
  assert.deepEqual(X.sceneTargets(SM, { dataSourceId: "sc-obs" }), ["sm"]);
  assert.deepEqual(X.sceneTargets(SM, { dataSourceId: "ds1-op-7" }), []);
  // A page filter on that layer filters it on the scene too.
  assert.deepEqual(X.filterTargets(SM, { dataSourceId: "sc-obs" }).map(x => x.targetId), ["sm#obs"]);
});

test("the map, table and chart become dashboard widgets with the experience's ids; legend and bookmarks become the map's panels", () => {
  const { raw, drawn, panels } = X.toDashboard(MODEL);
  assert.deepEqual([...drawn].sort(), ["ch", "m", "tb"]);
  const byId = Object.fromEntries(raw.desktopView.widgets.map(w => [w.id, w]));
  assert.equal(byId.m.type, "mapWidget");
  assert.equal(byId.m.itemId, "map0001");
  assert.deepEqual(byId.m.mapTools, [{ type: "searchTool" }]);
  // Step 91: the map's own Measure, My location and Select.
  assert.equal(byId.m.showMeasureTool, false);
  const tooled = X.toDashboard({ ...MODEL, widgets: { ...MODEL.widgets, m: { ...MODEL.widgets.m, config: { ...MODEL.widgets.m.config, toolConfig: { canMeasure: true, canLocate: true, canSelect: true } } } } });
  const tm = tooled.raw.desktopView.widgets.find(w => w.id === "m");
  assert.deepEqual([tm.showMeasureTool, tm.showLocate, tm.mapTools], [true, true, [{ type: "pageTool", tool: "select", name: "Select" }]]);
  assert.equal(byId.tb.type, "tableWidget");
  assert.deepEqual(byId.tb.datasets[0].dataSource, { type: "layerDataSource", itemId: "map0001", layerId: "op-7" });
  assert.deepEqual(byId.tb.columnSettings, [{ fieldName: "a", title: "A", visible: true }, { fieldName: "b", title: "b", visible: false }]);
  assert.equal(byId.ch.type, "pieChartWidget");
  assert.deepEqual(byId.ch.datasets[0].groupByFields, ["kind"]);
  assert.equal(byId.ch.datasets[0].statisticDefinitions[0].outStatisticFieldName, "n");
  assert.equal(byId.ch.chartConfig.series[0].type, "pieSeries");
  assert.deepEqual(panels.get("lg"), { kind: "legend", mapId: "m", bookmarks: null });
  assert.equal(panels.get("bm").kind, "bookmarks");
  assert.equal(panels.get("bm").bookmarks[0].name, "One");
  assert.deepEqual(panels.get("bg"), { kind: "basemap", mapId: "m", bookmarks: null, basemaps: { custom: null } });
  assert.equal(raw.desktopView.layout.rootElement.elements.length, 3);
});

test("the widgets ADR-361 draws are the first set; a route-event widget is not", () => {
  assert.ok(X.FIRST_SET.has("common/text"));
  assert.ok(X.FIRST_SET.has("arcgis/arcgis-map"));
  assert.ok(X.FIRST_SET.has("common/share"));
  assert.ok(X.FIRST_SET.has("arcgis/basemap-gallery"));
  assert.ok(!X.FIRST_SET.has("lrs/add-point-event"));
  assert.equal(X.kindOf("widgets/common/share/"), "common/share");
  assert.equal(X.kindName("arcgis/arcgis-map"), "Map");
  assert.equal(X.kindName("common/feature-report"), "Feature report");
});

test("an image kept with the item is addressed through its resources", () => {
  assert.equal(X.resourceUrl("${appResourceUrl}/images/widget_1/a.png", "abc"), "/sharing/rest/content/items/abc/resources/images/widget_1/a.png");
});

test("a widget placed by the builder is written as the format writes a placed element, and kept on the page", () => {
  const el = X.placeAt({ type: "WIDGET", widgetId: "widget_0", setting: { lockParent: true } }, { l: 10, t: 20, w: 30, h: 40 });
  assert.deepEqual(el.bbox, { left: "10%", right: "60%", top: "20%", bottom: "40%", width: "30%", height: "40%" });
  assert.deepEqual(el.setting.autoProps, { left: true, right: false, top: true, bottom: false });
  assert.equal(el.setting.lockParent, true, "a setting the builder does not write is kept");
  const off = X.placeAt({}, { l: 95, t: -5, w: 30, h: 0 });
  assert.equal(off.bbox.left, "95%");
  assert.equal(off.bbox.width, "5%", "never past the page's end");
  assert.equal(off.bbox.top, "0%");
  assert.equal(off.bbox.height, "1%", "never smaller than 1%");
});

test("a widget added by a click goes to the first free place, and where it covers least when none is free, said so", () => {
  assert.deepEqual(X.freeSpot({ content: {} }, 30, 10), { l: 2, t: 2 });
  const one = { content: { 0: X.placeAt({}, { l: 2, t: 2, w: 30, h: 10 }) } };
  assert.deepEqual(X.freeSpot(one, 30, 10), { l: 32, t: 2 });
  const full = { content: { 0: X.placeAt({}, { l: 0, t: 0, w: 100, h: 100 }) } };
  assert.deepEqual(X.freeSpot(full, 30, 10), { l: 2, t: 2, overlaps: true });
  // A widget filling all but a narrow strip at the end: the new one goes where it covers least of it.
  const crowd = { content: { 0: X.placeAt({}, { l: 0, t: 0, w: 75, h: 100 }) } };
  assert.deepEqual(X.freeSpot(crowd, 30, 10), { l: 67, t: 2, overlaps: true });
  // An element placed in pixels is not known in percent and does not hold its place.
  assert.deepEqual(X.freeSpot({ content: { 0: { bbox: { left: "10px", top: "10px", width: "100px", height: "100px" } } } }, 30, 10), { l: 2, t: 2 });
});

test("a chart counts by the first text field unless told otherwise, and sums or averages a number when told", () => {
  const fields = [{ name: "fid", type: "esriFieldTypeOID" }, { name: "n", type: "esriFieldTypeInteger" }, { name: "kind", type: "esriFieldTypeString" }, { name: "v", type: "esriFieldTypeDouble" }];
  const first = X.chartOf(fields, null);
  assert.equal(first.template, "bar");
  assert.deepEqual(first.webChart.dataSource.query.outStatistics, [{ statisticType: "count", onStatisticField: "fid", outStatisticFieldName: "count_of_fid" }]);
  assert.deepEqual(first.webChart.dataSource.query.groupByFieldsForStatistics, ["kind"]);
  assert.equal(first.webChart.series[0].type, "barSeries");
  assert.deepEqual(first.fields, ["kind", "fid"], "the fields it reads, for its data source use");
  const pie = X.chartOf(fields, { kind: "pie", x: "n", stat: "avg", on: "v" });
  assert.equal(pie.template, "pie");
  assert.equal(pie.webChart.series[0].type, "pieSeries");
  assert.equal(pie.webChart.series[0].y, "avg_of_v");
  assert.deepEqual(pie.webChart.dataSource.query.orderByFields, ["n ASC"]);
  assert.equal(X.chartOf(fields, { stat: "drop table" }).webChart.dataSource.query.outStatistics[0].statisticType, "count", "an unknown statistic is a count");
  assert.equal(X.chartOf([], null, "OID").webChart.dataSource.query.outStatistics[0].onStatisticField, "OID");
});

test("a text widget's paragraphs become lines and come back escaped, sized and aligned", () => {
  assert.equal(X.textLines('<p style="x">One &amp; two</p><p>Three<br>Four</p>'), "One & two\nThree\nFour");
  assert.equal(X.textHtml("a <b>\n\nc", 18, "center"), '<p style="text-align: center; font-size: 18px">a &lt;b&gt;</p><p style="text-align: center; font-size: 18px"><br></p><p style="text-align: center; font-size: 18px">c</p>');
  assert.equal(X.textHtml("plain", 0, "start"), "<p>plain</p>");
  assert.equal(X.textLines(X.textHtml("x \"y\" <z>", 0, "start")), "x \"y\" <z>");
});

test("a selection's actions are read from messageConfigs into the dashboard's events, unknown ones left alone", () => {
  const raw = {
    pages: {}, layouts: {},
    dataSources: { dataSource_1: { id: "dataSource_1", type: "WEB_MAP", itemId: "wm" } },
    widgets: {
      map: { id: "map", uri: "widgets/arcgis/arcgis-map/", useDataSources: [{ dataSourceId: "dataSource_1" }] },
      chart: { id: "chart", uri: "widgets/common/chart/", config: { webChart: { dataSource: { query: { groupByFieldsForStatistics: ["kind"] } }, series: [{ type: "barSeries", x: "kind" }] } }, useDataSources: [{ dataSourceId: "dataSource_1-op1", mainDataSourceId: "dataSource_1-op1", rootDataSourceId: "dataSource_1" }] },
      table: { id: "table", uri: "widgets/common/table/", config: { layersConfig: [{ useDataSource: { dataSourceId: "dataSource_1-op1", rootDataSourceId: "dataSource_1" } }] } },
      button: { id: "button", uri: "widgets/common/button/" },
    },
    messageConfigs: {
      messageConfig_1: { id: "messageConfig_1", widgetId: "chart", messageType: "DATA_RECORDS_SELECTION_CHANGE", actions: [
        { widgetId: "map", actionName: "zoomToFeature" },
        // As Portal wrote one (QA item accd12d4…): the message's data source is the chart's output, so the layer is the chart's own.
        { widgetId: "map", actionName: "filter", config: { messageUseDataSource: { dataSourceId: "chart_ouput" }, actionUseDataSource: null } },
        { widgetId: "table", actionName: "filter" },
        { widgetId: "map", actionName: "somethingElse" },
      ] },
      messageConfig_2: { id: "messageConfig_2", widgetId: "button", messageType: "BUTTON_CLICK", actions: [{ widgetId: "map", actionName: "zoomToFeature" }] },
    },
  };
  const m = X.read(raw);
  assert.deepEqual(X.selectionActions(m).get("chart"), [
    { action: "zoom", target: "map", layer: null }, { action: "filter", target: "map", layer: "op1" }, { action: "filter", target: "table", layer: null }]);
  assert.equal(X.selectionActions(m).has("button"), false, "a button's click is not a selection");
  const chart = X.toDashboard(m).raw.desktopView.widgets.find(w => w.id === "chart");
  assert.deepEqual(chart.events, [{ type: "selectionChanged", actions: [
    { type: "zoom", targets: [{ targetId: "map", by: "whereClause" }] },
    { type: "filter", targets: [{ targetId: "map#op1", by: "whereClause" }, { targetId: "table#main", by: "whereClause" }] }] }]);
});

test("the builder writes a selection's actions as the format does, keeping actions it does not offer", () => {
  const raw = {
    widgets: {
      map: { id: "map", uri: "widgets/arcgis/arcgis-map/" },
      list: { id: "list", uri: "widgets/common/list/", useDataSources: [{ dataSourceId: "ds-1", mainDataSourceId: "ds-1", rootDataSourceId: "ds" }] },
    },
    messageConfigs: { messageConfig_0: { id: "messageConfig_0", widgetId: "list", messageType: "DATA_RECORDS_SELECTION_CHANGE", actions: [{ widgetId: "map", actionName: "showPopup" }] } },
  };
  X.setSelectionActions(raw, "list", [{ action: "zoom", target: "map" }, { action: "filter", target: "map" }, { action: "filter", target: "gone" }], "1.17.0", 1000);
  const acts = raw.messageConfigs.messageConfig_0.actions;
  assert.deepEqual(acts.map(a => a.actionName), ["showPopup", "zoomToFeature", "filter"]);
  assert.equal(acts[1].actionId, "map-zoomToFeature-1000");
  assert.equal(acts[1].messageWidgetId, "list");
  assert.deepEqual(acts[2].config.actionUseDataSource, { dataSourceId: "ds-1", mainDataSourceId: "ds-1", rootDataSourceId: "ds" });
  assert.deepEqual(X.choicesOf(X.read({ ...raw, pages: {}, layouts: {}, dataSources: { ds: { id: "ds", type: "WEB_MAP", itemId: "w" } } }), "list"),
    [{ action: "zoom", target: "map" }, { action: "filter", target: "map" }]);
  X.setSelectionActions(raw, "list", []);
  assert.deepEqual(raw.messageConfigs.messageConfig_0.actions.map(a => a.actionName), ["showPopup"], "an action not offered stays");
  raw.messageConfigs.messageConfig_0.actions = [];
  X.setSelectionActions(raw, "list", []);
  assert.deepEqual(raw.messageConfigs, {}, "a message with no action goes");
});

test("a filter's condition is written as SQL a layer query takes, and refuses what is not a field or a number", () => {
  assert.equal(X.clauseSql("kind", "STRING_OPERATOR_IS", "park"), "kind = 'park'");
  assert.equal(X.clauseSql("kind", "STRING_OPERATOR_IS_NOT", "O'Hara"), "kind <> 'O''Hara'");
  assert.equal(X.clauseSql("name", "STRING_OPERATOR_CONTAINS", "50%"), "name LIKE '%50%%'");
  assert.equal(X.clauseSql("pop", "NUMBER_OPERATOR_IS_AT_LEAST", "1000"), "pop >= 1000");
  assert.equal(X.clauseSql("año", "NUMBER_OPERATOR_IS_AT_MOST", "-2.5"), "año <= -2.5");
  assert.throws(() => X.clauseSql("pop; DROP", "NUMBER_OPERATOR_IS", "1"));
  assert.throws(() => X.clauseSql("pop", "NUMBER_OPERATOR_IS", "lots"));
  assert.throws(() => X.clauseSql("pop", "NUMBER_OPERATOR_IS", ""));
  assert.throws(() => X.clauseSql("pop", "DATE_OPERATOR_IS_ON", "1"));
});

test("a filter widget's filters filter every widget reading their layer, joined as the widget says", () => {
  const use = { dataSourceId: "ds-op1", mainDataSourceId: "ds-op1", rootDataSourceId: "ds" };
  const other = { dataSourceId: "ds-op2", mainDataSourceId: "ds-op2", rootDataSourceId: "ds" };
  const parks = X.filterItem({ name: "Parks", use, fieldName: "kind", operator: "STRING_OPERATOR_IS", value: "park", auto: true });
  assert.equal(parks.sqlExprObj.sql, "kind = 'park'");
  assert.equal(parks.sqlExprObj.parts[0].jimuFieldName, "kind");
  const raw = {
    pages: {}, layouts: {},
    dataSources: { ds: { id: "ds", type: "WEB_MAP", itemId: "wm" } },
    widgets: {
      map: { id: "map", uri: "widgets/arcgis/arcgis-map/", useDataSources: [{ dataSourceId: "ds" }] },
      table: { id: "table", uri: "widgets/common/table/", config: { layersConfig: [{ useDataSource: use }] } },
      list: { id: "list", uri: "widgets/common/list/", useDataSources: [other] },
      filter: { id: "filter", uri: "widgets/common/filter/", label: "Kinds", config: { logicalOperator: "OR", filterItems: [
        parks,
        X.filterItem({ name: "Big", use, fieldName: "area", operator: "NUMBER_OPERATOR_IS_AT_LEAST", value: "10" }),
        { name: "Half made", useDataSource: other, sqlExprObj: null },
        // One made in Portal's builder, with two clauses: its SQL is read, its parts are not shown.
        { name: "Portal's", useDataSources: [other], sqlExprObj: { parts: [{}, {}], sql: "a = 1 AND b = 2" }, autoApplyWhenWidgetOpen: true },
      ] } },
    },
  };
  const m = X.read(raw);
  const items = X.filterItems(m.widgets.filter);
  assert.deepEqual(items.map(f => [f.name, f.sql, f.auto, !!f.part]),
    [["Parks", "kind = 'park'", true, true], ["Big", "area >= 10", false, true], ["Half made", "", false, false], ["Portal's", "a = 1 AND b = 2", true, false]]);
  const sources = X.filterSources(m, m.widgets.filter);
  assert.deepEqual([...sources.keys()], ["xbf:filter:ds-op1", "xbf:filter:ds-op2"]);
  const one = sources.get("xbf:filter:ds-op1");
  assert.equal(X.filterWhere(m.widgets.filter, one, new Set([0, 1])), "(kind = 'park') OR (area >= 10)");
  assert.equal(X.filterWhere(m.widgets.filter, one, new Set([1])), "area >= 10");
  assert.equal(X.filterWhere(m.widgets.filter, one, new Set()), "");
  assert.equal(X.filterWhere(m.widgets.filter, sources.get("xbf:filter:ds-op2"), new Set([2])), "", "a filter with no condition adds none");
  const d = X.toDashboard(m);
  const made = d.raw.desktopView.widgets.filter(w => w.type === "xbFilter");
  assert.deepEqual(made.filter(w => w.id.startsWith("xbf:")).map(w => [w.id, w.events[0].actions[0].targets.map(t => t.targetId)]),
    [["xbf:filter:ds-op1", ["map#op1", "table#main"]], ["xbf:filter:ds-op2", ["map#op2", "list#main"]]]);
  assert.equal(d.raw.desktopView.layout.rootElement.elements.some(e => e.widgetId.startsWith("xbf:")), false, "nothing draws a filter's source");
});

test("a Select widget's selection on a layer is shared with the tables and lists reading that layer, not a chart's", () => {
  const use = { dataSourceId: "ds-op1", mainDataSourceId: "ds-op1", rootDataSourceId: "ds" };
  const m = X.read({
    pages: {}, layouts: {},
    dataSources: { ds: { id: "ds", type: "WEB_MAP", itemId: "wm" }, ds2: { id: "ds2", type: "WEB_MAP", itemId: "other" } },
    widgets: {
      table: { id: "table", uri: "widgets/common/table/", config: { layersConfig: [{ useDataSource: use }] } },
      list: { id: "list", uri: "widgets/common/list/", useDataSources: [use] },
      chart: { id: "chart", uri: "widgets/common/chart/", useDataSources: [use] },
      elsewhere: { id: "elsewhere", uri: "widgets/common/list/", useDataSources: [{ dataSourceId: "ds2-op1", rootDataSourceId: "ds2" }] },
    },
  });
  assert.deepEqual(X.layerReaders(m, "wm", "op1"), ["table", "list"]);
  assert.deepEqual(X.layerReaders(m, "wm", "op2"), []);
  assert.equal(X.FIRST_SET.has("common/select"), true);
});

test("a page and a window are added as the format writes them, each with its own empty layout", () => {
  const raw = X.blank();
  const p = X.addPage(raw, "Second");
  assert.equal(p, "page_1");
  assert.equal(raw.pages.page_1.label, "Second");
  assert.equal(raw.layouts[raw.pages.page_1.layout.LARGE].type, "FIXED");
  assert.deepEqual(raw.pageStructure, [{ page_0: [] }, { page_1: [] }]);
  const m = X.read(raw);
  assert.deepEqual(m.pageOrder, ["page_0", "page_1"]);
  assert.equal(m.home, "page_0");
  const d = X.addDialog(raw, "Help");
  assert.equal(d, "dialog_0");
  assert.equal(raw.dialogs.dialog_0.label, "Help");
  assert.equal(raw.dialogs.dialog_0.mode, "FIXED");
  assert.equal(raw.dialogs.dialog_0.blockPage, true);
  assert.notEqual(raw.dialogs.dialog_0.layout.LARGE, raw.pages.page_1.layout.LARGE);
  assert.deepEqual(X.dialogSize(raw.dialogs.dialog_0, "SMALL"), { width: "480px", height: "360px", position: "MIDDLE_CENTER" });
  assert.deepEqual(X.dialogSize({ sizeMode: { LARGE: { width: "300px", height: "200px", position: null } } }, "LARGE"), { width: "300px", height: "200px", position: "MIDDLE_CENTER" });
  assert.deepEqual(X.dialogSize({}, "LARGE"), { width: "480px", height: "360px", position: "MIDDLE_CENTER" });
});

test("a window gets a size of its own on a phone, and follows the larger one again", () => {
  const d = { sizeMode: { LARGE: { position: "MIDDLE_CENTER", width: "600px", height: "400px", offsetX: 0, offsetY: 0 } } };
  assert.equal(X.dialogFollows(d, "SMALL"), true);
  assert.equal(X.dialogFollows(d, "LARGE"), false);
  const own = X.ownDialogSize(d, "SMALL");
  assert.deepEqual(own, d.sizeMode.LARGE, "a copy of the size it took");
  assert.notEqual(own, d.sizeMode.LARGE);
  own.width = "360px";
  assert.equal(X.dialogSize(d, "SMALL").width, "360px");
  assert.equal(X.dialogSize(d, "MEDIUM").width, "600px", "a medium screen still takes the large size");
  assert.equal(X.ownDialogSize(d, "SMALL"), own, "asked again, the same");
  assert.equal(X.followDialogSize(d, "SMALL"), true);
  assert.equal(X.dialogFollows(d, "SMALL"), true);
  assert.equal(X.followDialogSize(d, "LARGE"), false, "the large size is never removed");
  const bare = {};
  assert.deepEqual(X.ownDialogSize(bare, "MEDIUM"), { position: "MIDDLE_CENTER", width: "480px", height: "360px", offsetX: 0, offsetY: 0, widthMode: "CUSTOM", heightMode: "CUSTOM" });
});

test("what a container holds gets a layout of its own at a size, and follows the larger one again", () => {
  const raw = X.blank();
  raw.widgets.row = { id: "row", uri: "widgets/layout/row/", layouts: { DEFAULT: { LARGE: "layout_9" } } };
  raw.widgets.a = { id: "a", uri: "widgets/common/text/" };
  raw.layouts.layout_9 = { type: "ROW", content: { 0: { type: "WIDGET", widgetId: "a" } }, order: ["0"] };
  assert.equal(X.ownWidgetLayout(raw, "row", "NONE", "SMALL"), null, "no such slot");
  const small = X.ownWidgetLayout(raw, "row", "DEFAULT", "SMALL");
  assert.equal(raw.widgets.row.layouts.DEFAULT.SMALL, small);
  assert.deepEqual(raw.layouts[small], raw.layouts.layout_9, "a copy of the large one");
  assert.notEqual(raw.layouts[small], raw.layouts.layout_9);
  assert.equal(X.ownWidgetLayout(raw, "row", "DEFAULT", "SMALL"), small, "asked again, the same");
  assert.equal(X.widgetLayout(raw.widgets.row, "DEFAULT", "SMALL", "LARGE"), small, "the reader draws it on a phone");
  assert.equal(X.widgetLayout(raw.widgets.row, "DEFAULT", "MEDIUM", "LARGE"), "layout_9", "a medium screen still follows the large");
  raw.widgets.b = { id: "b", uri: "widgets/common/text/" };
  raw.layouts[small].content[1] = { type: "WIDGET", widgetId: "b" };
  assert.deepEqual(X.followWidgetLayout(raw, "row", "DEFAULT", "SMALL"), ["b"], "what was only on the phone goes");
  assert.equal(raw.widgets.row.layouts.DEFAULT.SMALL, undefined);
  assert.equal(raw.layouts[small], undefined);
  assert.ok(raw.widgets.a);
  assert.deepEqual(X.followWidgetLayout(raw, "row", "DEFAULT", "LARGE"), [], "the large layout is never removed");
});

test("a window gets a layout of its own at a size, puts back what it lacks, and follows again (step 19)", () => {
  const raw = X.blank();
  const id = X.addDialog(raw, "Window 1");
  const large = raw.dialogs[id].layout.LARGE;
  raw.widgets.a = { id: "a", uri: "widgets/common/text/" };
  raw.widgets.b = { id: "b", uri: "widgets/common/text/" };
  raw.layouts[large].content = { 0: { type: "WIDGET", widgetId: "a", bbox: { left: "0%", top: "0%", width: "50%", height: "50%" } },
    1: { type: "WIDGET", widgetId: "b", bbox: { left: "50%", top: "0%", width: "50%", height: "50%" } } };
  raw.layouts[large].order = ["0", "1"];
  assert.equal(X.dialogLayoutFollows(raw.dialogs[id], "SMALL"), true);
  assert.equal(X.dialogLayoutFollows(raw.dialogs[id], "LARGE"), false);
  assert.equal(X.ownDialogLayout(raw, "nope", "SMALL"), null);
  const small = X.ownDialogLayout(raw, id, "SMALL");
  assert.equal(raw.dialogs[id].layout.SMALL, small);
  assert.deepEqual(raw.layouts[small], raw.layouts[large], "a copy of the large one");
  assert.equal(X.dialogLayoutFollows(raw.dialogs[id], "SMALL"), false);
  assert.equal(X.layoutFor(raw.dialogs[id].layout, "SMALL"), small, "the reader draws it on a phone");
  assert.equal(X.layoutFor(raw.dialogs[id].layout, "MEDIUM"), large, "a medium screen still follows the large");
  X.removeFromLayout(raw.layouts[small], "b");
  assert.deepEqual(X.missingIn(raw, raw.dialogs[id].layout, "SMALL"), [{ id: "b", from: large }]);
  const key = X.putBackIn(raw, raw.dialogs[id].layout, "SMALL", "b");
  assert.deepEqual(raw.layouts[small].content[key].bbox, { left: "50%", top: "0%", width: "50%", height: "50%" });
  raw.widgets.c = { id: "c", uri: "widgets/common/text/" };
  raw.layouts[small].content.z = { type: "WIDGET", widgetId: "c" };
  assert.deepEqual(X.followDialogLayout(raw, id, "SMALL"), ["c"], "what was only on the phone goes");
  assert.equal(raw.dialogs[id].layout.SMALL, undefined);
  assert.ok(raw.widgets.a && raw.widgets.b);
  assert.deepEqual(X.followDialogLayout(raw, id, "LARGE"), [], "the large layout is never removed");
});

test("a container puts back at a size what its larger layout shows (step 21)", () => {
  const raw = X.blank();
  raw.widgets.col = { id: "col", uri: "widgets/layout/column/", layouts: { DEFAULT: { LARGE: "layout_9" } } };
  raw.widgets.a = { id: "a", uri: "widgets/common/text/" };
  raw.widgets.b = { id: "b", uri: "widgets/common/text/" };
  raw.layouts.layout_9 = { type: "COLUMN", content: { 0: { type: "WIDGET", widgetId: "a" }, 1: { type: "WIDGET", widgetId: "b" } }, order: ["0", "1"] };
  const small = X.ownWidgetLayout(raw, "col", "DEFAULT", "SMALL");
  X.removeFromLayout(raw.layouts[small], "a");
  const sizes = raw.widgets.col.layouts.DEFAULT;
  assert.deepEqual(X.missingIn(raw, sizes, "SMALL"), [{ id: "a", from: "layout_9" }]);
  assert.ok(X.putBackIn(raw, sizes, "SMALL", "a"), "a column puts it where it puts what is added");
  assert.deepEqual(X.missingIn(raw, sizes, "SMALL"), []);
  assert.ok(X.elements(raw.layouts[small]).some(el => el.widgetId === "a"));
});

test("a widget is removed at one size and put back there, where it was at the size it came from", () => {
  const raw = X.blank();
  raw.widgets.widget_0 = { id: "widget_0", uri: "widgets/common/text/" };
  raw.widgets.widget_1 = { id: "widget_1", uri: "widgets/common/text/" };
  raw.layouts.layout_0.content = { 0: { type: "WIDGET", widgetId: "widget_0", bbox: { left: "10%", top: "10%", width: "20%", height: "20%" } },
    1: { type: "WIDGET", widgetId: "widget_1", bbox: { left: "40%", top: "10%", width: "20%", height: "20%" } } };
  raw.layouts.layout_0.order = ["0", "1"];
  assert.deepEqual(X.missingAt(raw, "page_0", "SMALL"), [], "a size that follows another misses nothing");
  const small = X.ownLayout(raw, "page_0", "SMALL");
  assert.equal(X.removeFromLayout(raw.layouts[small], "widget_1"), true);
  assert.equal(X.removeFromLayout(raw.layouts[small], "widget_1"), false, "once only");
  assert.deepEqual(raw.layouts[small].order, ["0"]);
  assert.ok(X.isPlaced(raw, "widget_1"), "still on the large layout");
  assert.deepEqual(X.missingAt(raw, "page_0", "SMALL"), [{ id: "widget_1", from: "layout_0" }]);
  const key = X.putBack(raw, "page_0", "SMALL", "widget_1");
  assert.ok(key);
  assert.deepEqual(raw.layouts[small].content[key].bbox, { left: "40%", top: "10%", width: "20%", height: "20%" }, "where it was on the large layout");
  assert.equal(raw.layouts[small].order.at(-1), key);
  assert.deepEqual(X.missingAt(raw, "page_0", "SMALL"), []);
  assert.equal(X.putBack(raw, "page_0", "SMALL", "widget_1"), null, "nothing to put back twice");
  // Out of every layout, it is placed nowhere.
  X.removeFromLayout(raw.layouts[small], "widget_1"); X.removeFromLayout(raw.layouts.layout_0, "widget_1");
  assert.equal(X.isPlaced(raw, "widget_1"), false);
  // A grid keeps the place, empty.
  const grid = { type: "GRID", content: { a: { type: "WIDGET", widgetId: "widget_0", gridType: 3 } } };
  X.removeFromLayout(grid, "widget_0");
  assert.deepEqual(grid.content.a, { gridType: 3, isPending: true });
});

test("a size given its own layout copies the one it followed; following again removes what was placed only there", () => {
  const raw = X.blank();
  raw.widgets.widget_0 = { id: "widget_0", uri: "widgets/common/text/" };
  raw.layouts.layout_0.content = { 0: { type: "WIDGET", widgetId: "widget_0", bbox: { left: "10%", top: "10%", width: "20%", height: "20%" } } };
  raw.layouts.layout_0.order = ["0"];
  const medium = X.ownLayout(raw, "page_0", "MEDIUM");
  assert.equal(raw.pages.page_0.layout.MEDIUM, medium);
  assert.notEqual(medium, "layout_0");
  assert.deepEqual(raw.layouts[medium].content, raw.layouts.layout_0.content);
  assert.notEqual(raw.layouts[medium].content, raw.layouts.layout_0.content, "a copy, not the same object");
  assert.equal(X.ownLayout(raw, "page_0", "MEDIUM"), medium, "asked again, the same layout");
  // A phone's copy is of the medium layout, the one it followed.
  raw.layouts[medium].content[1] = { type: "WIDGET", widgetId: "widget_1" };
  raw.widgets.widget_1 = { id: "widget_1", uri: "widgets/common/text/" };
  const small = X.ownLayout(raw, "page_0", "SMALL");
  assert.equal(Object.keys(raw.layouts[small].content).length, 2);
  assert.deepEqual(X.followLayout(raw, "page_0", "MEDIUM"), [], "widget_1 is still on the phone's layout");
  assert.equal(raw.pages.page_0.layout.MEDIUM, undefined);
  assert.deepEqual(X.followLayout(raw, "page_0", "SMALL"), ["widget_1"]);
  assert.equal(raw.widgets.widget_1, undefined);
  assert.ok(raw.widgets.widget_0, "a widget of the large layout stays");
  assert.deepEqual(X.followLayout(raw, "page_0", "LARGE"), [], "the large layout is never removed");
  assert.equal(raw.pages.page_0.layout.LARGE, "layout_0");
});

test("a section holds views, a navigator steps through them, and a link names a page and a view", () => {
  const raw = X.blank();
  const page = Object.keys(raw.pages)[0];
  const lid = raw.pages[page].layout.LARGE;
  const sid = X.addSection(raw, lid, { l: 10, t: 10, w: 50, h: 40 }, "Story", "View 1");
  assert.equal(sid, "section_0");
  const el = Object.values(raw.layouts[lid].content).find(e => e.sectionId === sid);
  assert.equal(el.type, "SECTION");
  assert.equal(el.bbox.width, "50%");
  const v2 = X.addView(raw, sid, "View 2");
  const m = X.read(raw);
  assert.deepEqual(X.sectionViews(m, sid), ["view_0", v2]);
  assert.ok(raw.layouts[raw.views[v2].layout.LARGE], "a view has its own layout");
  const nav = { uri: "widgets/common/navigator/", config: { data: { type: "AUTO", section: sid, views: [] } } };
  assert.deepEqual(X.navigatorViews(m, nav), { section: sid, views: ["view_0", v2] });
  nav.config.data = { type: "CUSTOM", section: sid, views: [v2, "view_gone"] };
  assert.deepEqual(X.navigatorViews(m, nav).views, [v2], "a listed view the section no longer holds is left out");
  assert.deepEqual(X.navigatorViews(m, { config: { data: { section: "nowhere" } } }), { section: null, views: [] });
  assert.deepEqual(X.viewLink(m, `${page},${v2}`), { page, section: sid, view: v2 });
  assert.equal(X.viewLink(m, `${page},view_gone`), null);
  assert.equal(X.viewLink(m, "nonsense"), null);
  assert.deepEqual(X.unplacedSections(raw), []);
  delete raw.layouts[lid].content[Object.keys(raw.layouts[lid].content).find(k => raw.layouts[lid].content[k].sectionId === sid)];
  assert.deepEqual(X.unplacedSections(raw), [sid], "a section no layout places is found");
});

test("a phone stacks a section as it stacks a widget", () => {
  const order = X.stacked({ content: {
    a: { type: "SECTION", sectionId: "section_0", bbox: { left: "0%", top: "0%", width: "100%", height: "50%" } },
    b: { widgetId: "text", bbox: { left: "0%", top: "52%", width: "100%", height: "10%" } },
  } }, { text: { uri: "widgets/common/text/" } });
  assert.deepEqual(order.map(e => e.sectionId || e.widgetId), ["section_0", "text"]);
  assert.equal(order[0].stackHeight, "max(120px, 50vh)");
});

test("a share widget offers what its mode's list enables, and shares by each site's public address", () => {
  const w = { config: { uiMode: "INLINE", inline: { items: [{ id: "facebook", enable: false }, { id: "qrcode", enable: true }, { id: "sharelink", enable: true }, { id: "mystery", enable: true }] },
    popup: { items: [{ id: "email", enable: true }] } } };
  assert.deepEqual(X.shareItems(w), ["qrcode", "sharelink"], "in the list's order, known ones only");
  w.config.uiMode = "POPUP";
  assert.deepEqual(X.shareItems(w), ["email"]);
  assert.deepEqual(X.shareItems({ config: {} }), ["sharelink"], "a widget with no list still shares its link");
  const url = "https://h.example/studio/experience.html?id=a b";
  assert.equal(X.shareTarget("email", url, "T & U"), "mailto:?subject=T%20%26%20U&body=https%3A%2F%2Fh.example%2Fstudio%2Fexperience.html%3Fid%3Da%20b");
  assert.match(X.shareTarget("facebook", url), /^https:\/\/www\.facebook\.com\/sharer\/sharer\.php\?u=https%3A/);
  assert.match(X.shareTarget("twitter", url, "T"), /^https:\/\/x\.com\/intent\/tweet\?url=.*&text=T$/);
  assert.equal(X.shareTarget("qrcode", url), null, "a tool, not an address");
});

test("a card's link is not drawn round a control it holds", () => {
  const raw = { widgets: {
    card: { id: "card", uri: "widgets/common/card/", layouts: { DEFAULT: { LARGE: "l1" } } },
    t1: { id: "t1", uri: "widgets/common/text/", config: { text: "<p>Plain</p>" } },
    t2: { id: "t2", uri: "widgets/common/text/", config: { text: "<p><a href='x'>link</a></p>" } },
    b: { id: "b", uri: "widgets/common/button/", config: {} },
  }, layouts: { l1: { type: "FIXED", content: { 0: { widgetId: "t1" } } } }, pages: {} };
  const m = () => X.read(raw);
  assert.equal(X.holdsControls(m(), raw.widgets.card), false);
  raw.layouts.l1.content[1] = { widgetId: "t2" };
  assert.equal(X.holdsControls(m(), raw.widgets.card), true, "a text with a link in it");
  raw.layouts.l1.content = { 0: { widgetId: "b" } };
  assert.equal(X.holdsControls(m(), raw.widgets.card), true, "a button");
});

test("a widget controller opens the widgets its controller layout places, in their order", () => {
  const raw = { widgets: {
    ctl: { id: "ctl", uri: "widgets/common/controller/", layouts: { controller: { LARGE: "l1", SMALL: "l2" } } },
    lg: { id: "lg", uri: "widgets/arcgis/legend/" }, ly: { id: "ly", uri: "widgets/arcgis/map-layers/" },
  }, layouts: { l1: { type: "FIXED", order: ["1", "0"], content: { 0: { widgetId: "lg" }, 1: { widgetId: "ly" }, 2: { widgetId: "gone" } } },
    l2: { type: "FIXED", content: { 0: { widgetId: "lg" } } } }, pages: {} };
  const m = X.read(raw);
  assert.deepEqual(X.controllerWidgets(m, raw.widgets.ctl), ["ly", "lg"], "the layout's order; a widget it names that is gone is left out");
  assert.deepEqual(X.controllerWidgets(m, raw.widgets.ctl, "SMALL"), ["lg"], "a phone's own list");
  assert.equal(X.iconOf("arcgis/legend"), X.ICON.legend);
  assert.equal(X.iconOf("lrs/identify"), X.ICON.widget, "a kind without an icon gets a plain frame");
});

test("coordinates: the systems drawn here, once each, in the configuration's order; latitude and longitude by default", () => {
  const w = c => ({ uri: "widgets/arcgis/coordinates/", config: { coordinateSystem: c } });
  assert.deepEqual(X.coordinateSystems(w([])).map(s => s.wkid), [4326]);
  assert.deepEqual(X.coordinateSystems(w([{ wkid: "102100" }, { crs: { wkid: 4326 } }, { wkid: 3857 }, { wkid: 2193 }])).map(s => [s.wkid, s.how]), [[3857, "mercator"], [4326, "degrees"], [2193, "server"]]);
  assert.deepEqual(X.coordinateSystems({ uri: "widgets/arcgis/coordinates/" }).map(s => s.wkid), [4326]);
  const deg = X.coordinateSystems({ config: {} })[0];
  assert.equal(X.coordinateLine(deg, [-0.12345678, 51.5], "en"), "51.50000° N, 0.12346° W");
  assert.equal(X.coordinateLine({ ...X.coordinateSystems(w([{ wkid: 3857 }]))[0] }, [3230000.4, 5000000], "en"), "x 3,230,000 m  y 5,000,000 m");
  assert.equal(X.coordinateLine(deg, [NaN, 1]), "");
});

test("feature info is the dashboard's details widget, and a table on its layer narrows it to the row picked there", () => {
  const m = X.read({
    dataSources: { ds1: { id: "ds1", type: "WEB_MAP", itemId: "map0001", childDataSourceJsons: { "op-7": { id: "op-7", type: "FEATURE_LAYER" } } } },
    pages: { p: { id: "p", layout: { LARGE: "l" } } }, layouts: { l: { type: "FIXED", content: {} } },
    widgets: {
      tb: { id: "tb", uri: "widgets/common/table/", config: { layersConfig: [{ useDataSource: { dataSourceId: "ds1-op-7", rootDataSourceId: "ds1" }, tableFields: [] }] } },
      fi: { id: "fi", uri: "widgets/arcgis/feature-info/", useDataSources: [{ dataSourceId: "ds1-op-7", rootDataSourceId: "ds1" }], config: { title: false, noDataMessage: "Pick a row." } },
      lone: { id: "lone", uri: "widgets/arcgis/feature-info/", config: {} },
    },
  });
  const d = X.toDashboard(m);
  const byId = Object.fromEntries(d.raw.desktopView.widgets.map(w => [w.id, w]));
  assert.equal(byId.fi.type, "detailsWidget");
  assert.equal(byId.fi.showTitle, false);
  assert.deepEqual(byId.fi.noDataState, { text: "Pick a row." });
  assert.ok(!byId.lone, "one with no layer is not drawn");
  assert.deepEqual(byId.tb.events, [{ type: "selectionChanged", actions: [{ type: "filter", targets: [{ targetId: "fi#main", by: "whereClause" }] }] }]);
  assert.ok(X.layerReaders(m, "map0001", "op-7").includes("fi"));
  assert.ok(X.FIRST_SET.has("arcgis/feature-info"));
});

test("a GRID layout is a tree of splits, tabs and leaves; a missing child and a loop are passed over", () => {
  const L = { type: "GRID", setting: { rootItem: "2" }, content: {
    0: { type: "WIDGET", widgetId: "w10", gridType: 3, bbox: { width: 39.57 }, parent: "2" },
    1: { type: "WIDGET", widgetId: "w7", gridType: 3, parent: "4", bbox: { width: 100 } },
    2: { gridType: 1, bbox: { width: 100 }, children: ["0", "4", "9"] },
    3: { type: "SECTION", sectionId: "s1", gridType: 3, parent: "4", bbox: { width: 100 } },
    4: { gridType: 2, parent: "2", bbox: { width: 60.43 }, children: ["1", "3", "2"], activeTab: 1 },
    5: { gridType: 3, isPending: true, bbox: { width: 50 } },
  } };
  const t = X.gridTree(L);
  assert.equal(t.kind, "down");
  assert.deepEqual(t.children.map(c => [c.kind, c.share]), [["leaf", 39.57], ["tabs", 60.43]]);
  assert.equal(t.children[0].widgetId, "w10");
  assert.equal(t.children[1].activeTab, 1);
  assert.deepEqual(t.children[1].children.map(c => c.widgetId || c.sectionId), ["w7", "s1"]);
  assert.equal(X.gridTree({ content: { a: { gridType: 0, children: ["b"] }, b: { gridType: 3, isPending: true } } }).children[0].empty, true);
  assert.equal(X.gridTree({ content: {} }), null);
});

test("a FLEX_ROW element's box and an accordion's open items", () => {
  assert.deepEqual(X.flowStyle({ bbox: { width: "1160px", height: "39px" }, setting: { autoProps: { height: "AUTO", width: "STRETCH" }, style: { alignSelf: "center" } } }),
    { width: "100%", height: "auto", alignSelf: "center" });
  assert.deepEqual(X.flowStyle({ bbox: { width: "100.00px", height: "100px" }, setting: { heightMode: "ratio", aspectRatio: 1, autoProps: { height: "CUSTOM" } } }),
    { width: "100.00px", aspectRatio: "1" });
  assert.deepEqual(X.flowStyle({ bbox: { width: "200px", height: "39px" } }), { width: "200px", height: "39px" });
  const acc = (c) => ({ uri: "widgets/layout/accordion/", config: c });
  assert.deepEqual([...X.accordionOpen(acc({ expandedItems: ["b", "gone", "a"] }), ["a", "b", "c"])], ["b", "a"]);
  assert.deepEqual([...X.accordionOpen(acc({ expandedItems: ["b", "a"], singleMode: true }), ["a", "b"])], ["b"]);
  assert.deepEqual([...X.accordionOpen(acc({}), ["a"])], []);
});

test("a Measurement follows its map as the dashboard's measure panel, with its units", () => {
  const m = X.read({ pages: { p: { id: "p", layout: { LARGE: "l" }, isDefault: true } }, layouts: { l: { type: "FIXED", content: {
      0: { type: "WIDGET", widgetId: "map", bbox: {} }, 1: { type: "WIDGET", widgetId: "me", bbox: {} } } } },
    widgets: { map: { id: "map", uri: "widgets/arcgis/arcgis-map/", config: { initialMapDataSourceID: "ds" } },
      me: { id: "me", uri: "widgets/arcgis/measurement/", useMapWidgetIds: ["map"], config: { enableDistance: true, defaultDistanceUnit: "feet", enableArea: false, defaultAreaUnit: "acres" } } },
    dataSources: { ds: { id: "ds", type: "WEB_MAP", itemId: "wm" } } });
  const dash = X.toDashboard(m, "LARGE");
  const p = dash.panels.get("me");
  assert.equal(p.kind, "measure");
  assert.equal(p.mapId, "map");
  assert.deepEqual(p.measure, { distance: true, area: false, distanceUnit: "feet", areaUnit: "acres", arrangement: "CLASSIC" });
  assert.deepEqual(X.measureOptions({ config: { enableDistance: false, enableArea: false } }), { distance: true, area: true, distanceUnit: "metric", areaUnit: "metric", arrangement: "CLASSIC" });
  assert.equal(X.measureOptions({ config: { arrangement: "TOOLBAR" } }).arrangement, "TOOLBAR", "its toolbar arrangement (step 80)");
});

test("a Query's items: the clauses that ask, the SQL it always carries, its title", () => {
  const w = { uri: "widgets/arcgis/query/", config: { queryItems: [
    { configId: "1", name: "Parcels", useDataSource: { dataSourceId: "ds-1" }, attributeFilterLabel: "Find a parcel", resultTitleExpression: "{PIN} {Owner}",
      sqlExprObj: { logicalOperator: "AND", sql: "((Searchable = 'Yes'))", parts: [
        { type: "SINGLE", jimuFieldName: "NAME", operator: "STRING_OPERATOR_CONTAINS", displayType: "USE_ASK_FOR_VALUE",
          valueOptions: { sourceType: "USER_INPUT", inputEditor: "TEXT_BOX", value: null }, askForValueOptions: { label: "Name:", hint: "ex. Smith" }, caseSensitive: false },
        { type: "SINGLE", jimuFieldName: "Searchable", operator: "STRING_OPERATOR_IS", displayType: "NONE", valueOptions: { value: [{ value: "Yes" }] } },
        { type: "SET", parts: [{ type: "SINGLE", jimuFieldName: "AMT", operator: "NUMBER_OPERATOR_IS_BETWEEN", displayType: "USE_ASK_FOR_VALUE",
          valueOptions: { sourceType: "USER_INPUT", inputEditor: "DOUBLE_NUMBER_SELECTOR" } }] },
        { type: "SINGLE", jimuFieldName: "CLASS", operator: "STRING_OPERATOR_IS_ANY_OF", displayType: "USE_ASK_FOR_VALUE",
          valueOptions: { sourceType: "MULTIPLE_PREDEFINED", inputEditor: "MULTIPLE_PREDEFINED_SELECTOR", value: [{ value: "R", label: "Residential" }, { value: "C", label: "Commercial" }] } },
      ] } },
    "junk",
  ] } };
  const [q] = X.queryItems(w);
  assert.equal(q.name, "Parcels");
  assert.equal(q.fixed, "((Searchable = 'Yes'))");
  assert.deepEqual(q.asks.map(a => [a.key, a.field, a.editor]), [["a0", "NAME", "TEXT_BOX"], ["a1", "AMT", "DOUBLE_NUMBER_SELECTOR"], ["a2", "CLASS", "MULTIPLE_PREDEFINED_SELECTOR"]]);
  assert.equal(q.asks[0].label, "Name:");
  assert.deepEqual(q.asks[2].values, [{ value: "R", label: "Residential" }, { value: "C", label: "Commercial" }]);
  assert.equal(X.querySql(q, {}), "((Searchable = 'Yes'))");
  assert.equal(X.querySql(q, { a0: " o'Neil ", a1: { from: "10", to: "" }, a2: ["R", "C"] }),
    "(((Searchable = 'Yes'))) AND (UPPER(NAME) LIKE '%O''NEIL%') AND (AMT >= 10) AND (UPPER(CLASS) IN ('R', 'C'))");
  assert.equal(X.queryTitle(q.title, { pin: "01-22", OWNER: "Ada" }), "01-22 Ada");
  assert.equal(X.querySql({ fixed: "", join: "AND", asks: [] }), "1=1");
});

test("a Query's asking clauses, one by one", () => {
  const c = (operator, answer, extra = {}) => X.queryClause({ field: "F", operator, ...extra }, answer);
  assert.equal(c("STRING_OPERATOR_IS", "ab", { caseSensitive: true }), "F = 'ab'");
  assert.equal(c("STRING_OPERATOR_STARTS_WITH", "01"), "UPPER(F) LIKE '01%'");
  assert.equal(c("STRING_OPERATOR_IS", "  "), "");
  assert.equal(c("NUMBER_OPERATOR_IS", "1015"), "F = 1015");
  assert.equal(c("NUMBER_OPERATOR_IS_BETWEEN", { from: "1", to: "5" }), "F BETWEEN 1 AND 5");
  assert.equal(c("NUMBER_OPERATOR_IS_ANY_OF", ["1", "", "2"]), "F IN (1, 2)");
  assert.equal(c("DATE_OPERATOR_IS_BETWEEN", { from: "2025-08-12", to: "2025-08-13" }),
    "F BETWEEN TIMESTAMP '2025-08-12 00:00:00' AND TIMESTAMP '2025-08-13 23:59:59'");
  assert.equal(c("DATE_OPERATOR_IS_BETWEEN", { to: "2025-08-13" }), "F <= TIMESTAMP '2025-08-13 23:59:59'");
  assert.throws(() => c("NUMBER_OPERATOR_IS", "1 OR 1=1"), /not a number/);
  assert.throws(() => X.queryClause({ field: "F; DROP", operator: "STRING_OPERATOR_IS" }, "x"), /not a field name/);
  assert.throws(() => c("STRING_OPERATOR_SOUNDS_LIKE", "x"), /not a condition/);
});

test("a Print offers its own templates the server composes, the formats it allows, and starts where it says", () => {
  const o = X.printOptions({ config: {
    printCustomTemplate: [
      { label: "Wide", layout: "A4 Landscape", format: "png32", layoutOptions: { titleText: "Parcels" } },
      { label: "Odd", layout: "Poster 2x3" },
      { label: "Picture", layout: "MAP_ONLY" },
    ],
    formatList: ["pdf", "png32", "svg", "jpg"], defaultFormat: "svg", commonSetting: { exportOptions: { dpi: 600 } } } });
  assert.deepEqual(o.templates.map(t => t.layout), ["A4 Landscape", "MAP_ONLY"]);
  assert.deepEqual(o.formats, ["pdf", "png32", "jpg"]);
  assert.equal(o.format, "png32", "a format the server does not write is not the default; the first template's is");
  assert.equal(o.title, "Parcels");
  assert.equal(o.dpi, 300);
});

test("a Print with nothing of its own offers every layout and format the server has", () => {
  const o = X.printOptions({ config: {} });
  assert.equal(o.templates.length, X.PRINT_LAYOUTS.length);
  assert.equal(o.templates.at(-1).label, "Map only");
  assert.deepEqual(o.formats, [...X.PRINT_FORMATS]);
  assert.equal(o.format, "pdf");
  assert.equal(o.title, "");
  assert.equal(o.dpi, 96);
});

test("what a print draws is written as Export Web Map takes it", () => {
  const json = X.printWebMap({ extent: [1, 2, 3, 4], layers: [
    { id: "a", title: "Roads", url: "/rest/services/r/FeatureServer/0", opacity: 0.5, where: "kind = 'A'", drawingInfo: { renderer: { type: "simple" } } },
    { id: "b", url: "" },
    { id: "c", title: "Plain", url: "/rest/services/p/FeatureServer/0" },
  ], baseMap: { baseMapLayers: [] }, title: "Plan", dpi: 150, width: 800.4, height: 600 });
  assert.deepEqual(json.mapOptions.extent, { xmin: 1, ymin: 2, xmax: 3, ymax: 4, spatialReference: { wkid: 102100 } });
  assert.equal(json.operationalLayers.length, 2, "a layer with no address is not sent");
  assert.deepEqual(json.operationalLayers[0].layerDefinition, { definitionExpression: "kind = 'A'", drawingInfo: { renderer: { type: "simple" } } });
  assert.equal(json.operationalLayers[0].opacity, 0.5);
  assert.equal("layerDefinition" in json.operationalLayers[1], false);
  assert.deepEqual(json.exportOptions, { dpi: 150, outputSize: [800, 600] });
  assert.equal(json.layoutOptions.titleText, "Plan");
  assert.deepEqual(json.baseMap, { baseMapLayers: [] });
});

test("a Draw offers the tools it lists that Studio has, in Portal's order, and keeps a tool on only in continuous mode", () => {
  const pick = o => ({ tools: o.tools, continuous: o.continuous, measure: o.measure });
  assert.deepEqual(pick(X.drawOptions({ config: { drawingTools: ["circle", "text", "point", "freehandPolygon"], drawMode: "continuous", measurementsInfo: { enableMeasurements: true } } })),
    { tools: ["point", "circle", "freehandPolygon", "text"], continuous: true, measure: true });
  assert.deepEqual(pick(X.drawOptions({ config: { drawingTools: ["mesh"], drawMode: "single" } })), { tools: [...X.DRAW_FIRST], continuous: false, measure: false });
  assert.deepEqual(pick(X.drawOptions({})), { tools: [...X.DRAW_FIRST], continuous: true, measure: false });
});

test("a Draw's measurements: the units it switches on, its decimals, its label, and whether it is a toolbar", () => {
  const o = X.drawOptions({ config: { arrangement: "Toolbar", measurementsInfo: { enableMeasurements: true, decimalPlaces: { point: 4, line: 1, area: 2 },
    fontsColor: [10, 20, 30, 0.5], fontsSize: 14, haloColor: [255, 255, 255, 1], haloSize: 3 },
    measurementsUnitsInfos: [{ type: "Polyline", value: "miles", activated: true }, { type: "Polyline", value: "meters", activated: false, actived: true },
      { type: "Polygon", value: "acres", actived: true }, { type: "Polygon", value: "furlongs", actived: true }, { type: "Point", value: "dms", activated: true }] } });
  assert.deepEqual(o.units, { Point: ["dms"], Polyline: ["miles"], Polygon: ["acres"] }, "activated wins over actived; an unknown unit is left out");
  assert.deepEqual(o.decimals, { point: 4, line: 1, area: 2 });
  assert.deepEqual(o.label, { size: 14, colour: "rgba(10,20,30,0.5)", halo: "rgba(255,255,255,1)", haloSize: 3 });
  assert.equal(o.toolbar, true);
  const plain = X.drawOptions({ config: {} });
  assert.deepEqual([plain.decimals, plain.toolbar, plain.label.size], [{ point: 5, line: 3, area: 3 }, false, 12], "the survey's usual decimals");
  assert.equal(X.drawPointText([28.976543, 41.012345], "dd", 3, "en"), "41.012° N, 28.977° E");
  assert.equal(X.drawPointText([-0.5, -33.5], "dms", 5, "en"), "33° 30′ 0″ S, 0° 30′ 0″ W");
  assert.equal(X.drawPointText([28.9999999, 41], "dms", 1, "en"), "41° 0′ 0″ N, 29° 0′ 0″ E", "a second rounded to 60 carries");
  const D = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "dashboard-core.js"));
  assert.equal(D.measureText("length", 1234.5678, "kilometers", "en", 1), "1.2 km");
  assert.equal(D.measureText("area", 20000, "hectares", "en", 3), "2 ha");
});

test("a template named as one of the server's layouts is the server's, said in the reader's language; another name is the author's", () => {
  const o = X.printOptions({ config: { printCustomTemplate: [{ label: "A4 Portrait", layout: "A4 Portrait" }, { label: "MAP_ONLY", layout: "MAP_ONLY" }, { label: "Site plan", layout: "A3 Landscape" }] } });
  assert.deepEqual(o.templates.map(t => [t.label, t.own]), [["A4 Portrait", false], ["Map only", false], ["Site plan", true]]);
});

test("a Near Me reads its map's settings: distance, unit, the map area, and each layer it searches", () => {
  const use = { dataSourceId: "ds_1-a", mainDataSourceId: "ds_1-a", rootDataSourceId: "ds_1" };
  const o = X.nearMeOptions({ config: { configInfo: { ds_1: {
    searchSettings: { headingLabel: "Location", bufferDistance: 500, distanceUnits: "feet", searchByActiveMapArea: false, showDistanceSettings: true },
    analysisSettings: { layersInfo: [
      { label: "Parcels", useDataSource: use, analysisInfo: { analysisType: "proximity", displayField: "PIN", includeApproxDistance: true, expandOnOpen: true, highlightColorOnMap: "#f507f5" } },
      { label: "Hospitals", useDataSource: use, analysisInfo: { analysisType: "closest", highlightColorOnMap: "var(--org-button-bg)" } }] } } },
    generalSettings: { noResultsFoundText: "No results found." } } }, "ds_1");
  assert.equal(o.distance, 500);
  assert.equal(o.unit, "feet");
  assert.equal(o.heading, "Location");
  assert.deepEqual(o.layers.map(l => [l.label, l.type, l.displayField, l.approx, l.open]), [["Parcels", "proximity", "PIN", true, true], ["Hospitals", "closest", "", true, false]]);
  assert.equal(o.layers[1].colour, "#f507f5", "a colour that is a theme variable falls back to the default");
  assert.equal(o.noResults, "No results found.");
});

test("a distance asked of a Web Mercator layer reaches as far as the latitude stretches its metres", () => {
  assert.ok(Math.abs(X.mercatorStretch([39.95]) - 1.001 / Math.cos(39.95 * Math.PI / 180)) < 1e-12);
  assert.equal(X.mercatorStretch([10, -60]), 1.001 / Math.cos(60 * Math.PI / 180), "the latitude farthest from the equator");
  assert.equal(X.mercatorStretch([89.9]), 1.001 / Math.cos(85 * Math.PI / 180), "no farther than at 85°");
  assert.equal(X.mercatorStretch([]), 1.001);
});

test("a Near Me layer names the fields its results are downloaded with, the distance among them", () => {
  const use = { dataSourceId: "ds_1-a", mainDataSourceId: "ds_1-a", rootDataSourceId: "ds_1" };
  const o = X.nearMeOptions({ config: { configInfo: { ds_1: { analysisSettings: { layersInfo: [
    { label: "Gardens", useDataSource: use, analysisInfo: { analysisType: "proximity", fieldsToExport: ["Name", " Address ", "", 7, "esriCTApproxDistance"] } },
    { label: "Plain", useDataSource: use, analysisInfo: { analysisType: "proximity" } }] } } } } }, "ds_1");
  assert.deepEqual(o.layers.map(l => l.exportFields), [["Name", "Address", "esriCTApproxDistance"], []]);
});

test("a Near Me with no unit named reads kilometres, and no distance is none", () => {
  const o = X.nearMeOptions({ config: { configInfo: { other: { searchSettings: { bufferDistance: 0, distanceUnits: "" } } } } }, "ds_1");
  assert.equal(o.unit, "kilometers");
  assert.equal(o.distance, 0);
  assert.deepEqual(o.layers, []);
});

test("what Near Me found is nearest first, and closest keeps one", () => {
  const found = [{ id: 1, distance: 30 }, { id: 2, distance: 10 }, { id: 3, distance: 20 }, { id: 4 }];
  assert.deepEqual(X.nearSorted(found, { type: "proximity" }).map(f => f.id), [2, 3, 1]);
  assert.deepEqual(X.nearSorted(found, { type: "closest" }).map(f => f.id), [2]);
  assert.deepEqual(X.nearSorted(found, { type: "proximity", byDistance: false }).map(f => f.id), [1, 2, 3]);
});

test("a Near Me sorts by a field, groups by one or two, and offers the location's tools it names", () => {
  const use = { dataSourceId: "ds_1-a", mainDataSourceId: "ds_1-a", rootDataSourceId: "ds_1" };
  const o = X.nearMeOptions({ config: { configInfo: { ds_1: {
    searchSettings: { showInputAddress: true, activeToolWhenWidgetOpens: "polygon", sketchTools: { showPoint: false, showPolyline: true, showPolygon: true } },
    analysisSettings: { layersInfo: [
      { label: "Schools", useDataSource: use, analysisInfo: { analysisType: "proximity", sortFeaturesByDistance: false, sortFeatures: { sortFeaturesByField: "NAME", sortFeaturesOrder: "DESC" },
        groupFeaturesEnabled: true, groupFeatures: { groupFeaturesByField: "KIND", groupFeaturesOrder: "ASC", sortGroupsByCount: true, noValueGroupLabel: "Other" },
        subGroupFeaturesEnabled: true, subGroupFeatures: { subGroupFeaturesByField: "DISTRICT", subGroupFeaturesOrder: "DESC", noValueSubGroupLabel: "" } } },
      { label: "Bad", useDataSource: use, analysisInfo: { sortFeaturesByDistance: false, sortFeatures: { sortFeaturesByField: "x; drop" }, groupFeaturesEnabled: false, groupFeatures: { groupFeaturesByField: "KIND" } } }] } } } } }, "ds_1");
  assert.deepEqual([o.tools, o.opening, o.address], [["polyline", "polygon"], "polygon", true]);
  assert.deepEqual(o.layers[0].sort, { field: "NAME", order: "DESC" });
  assert.deepEqual(o.layers[0].group, { field: "KIND", order: "ASC", byCount: true, none: "Other", sub: { field: "DISTRICT", order: "DESC", byCount: false, none: "" } });
  assert.deepEqual([o.layers[1].sort, o.layers[1].group], [null, null], "a field not named as a column, and grouping off");
  assert.deepEqual(X.nearMeOptions({ config: {} }, "x").tools, ["point"], "a point when nothing is said");
  const rows = [{ id: 1, distance: 5, attributes: { NAME: "b", KIND: "High", DISTRICT: "N" } }, { id: 2, distance: 3, attributes: { NAME: "a10", KIND: "Primary", DISTRICT: "S" } },
    { id: 3, distance: 9, attributes: { NAME: "a9", KIND: "Primary", DISTRICT: "N" } }, { id: 4, distance: 1, attributes: { NAME: null, KIND: null } }];
  assert.deepEqual(X.nearSorted(rows, o.layers[0]).map(r => r.id), [1, 2, 3, 4], "by name, descending, numbers within text compared as numbers, none last");
  const g = X.nearGroups(X.nearSorted(rows, o.layers[0]), o.layers[0].group);
  assert.deepEqual(g.map(x => [x.label, x.rows.map(r => r.id)]), [["Primary", [2, 3]], ["High", [1]], ["Other", [4]]], "the largest group first, the author's label for none");
  assert.deepEqual(g[0].groups.map(x => [x.label, x.rows.map(r => r.id)]), [["S", [2]], ["N", [3]]], "each group grouped again, descending");
  assert.equal(X.nearGroups(rows, null), null);
});

test("a Swipe reads its map's two sides as the web map's layer ids, and where the divider starts", () => {
  const o = X.swipeOptions({ config: { swipeMode: "SWIPE_BETWEEN_LAYERS_OF_ONE_MAP", swipeStyle: "SIMPLE_HORIZONTAL",
    swipeMapViewList: { "widget_1-ds_4": { leadingLayersId: ["widget_1-ds_4-roads"], trailingLayersId: ["widget_1-ds_4-rivers", "widget_1-ds_4-lakes"] } },
    styleConfig: { defaultActivation: true, sliderPosition: { distance: 65, unit: "%" } } } }, "widget_1", "ds_4");
  assert.deepEqual(o, { oneMap: true, leading: ["roads"], trailing: ["rivers", "lakes"], position: 65, on: true, divider: "", handle: "",
    vertical: false, scroll: null, leadingName: "", trailingName: "", details: true, showLayers: false, allowOff: false, order: [] });
  const styled = X.swipeOptions({ config: { styleConfig: { dividerColor: "var(--secondary-800)", handleColor: "#abdacc; background:url(x)" } } }, "widget_1", "ds_4");
  assert.equal(styled.divider, "var(--secondary-800)");
  assert.equal(styled.handle, "", "anything but a colour is not taken");
  const none = X.swipeOptions({ config: { swipeMode: "SWIPE_BETWEEN_WEBMAPS_OR_WEBSCENES", styleConfig: { defaultActivation: false } } }, "widget_1", "ds_4");
  assert.deepEqual(none, { oneMap: false, leading: [], trailing: [], position: 50, on: false, divider: "", handle: "",
    vertical: false, scroll: null, leadingName: "", trailingName: "", details: true, showLayers: false, allowOff: false, order: [] });
});

test("a Swipe across the map, a scroll through layers, the sides' names and the order of two web maps (§5.35 step 36)", () => {
  const o = X.swipeOptions({ config: { swipeStyle: "SIMPLE_VERTICAL", leadingLayersAlias: " Before ", trailingLayersAlias: "After",
    styleConfig: { detailsVisibility: false, toggleLayerVisibility: true, isAllowDeactivateLayers: true }, mapUseDataSourcesOrderList: ["ds_2", "ds_1", 7] } }, "widget_1", "ds_1");
  assert.deepEqual([o.vertical, o.scroll, o.leadingName, o.trailingName, o.details, o.showLayers, o.allowOff, o.order],
    [true, null, "Before", "After", false, true, true, ["ds_2", "ds_1"]]);
  const sc = X.swipeOptions({ config: { swipeStyle: "ADVANCED_HORIZONTAL", scrollMapViewList: { "widget_1-ds_1": ["widget_1-ds_1-a", "widget_1-ds_1-b", "widget_1-ds_1-c"] } } }, "widget_1", "ds_1");
  assert.deepEqual([sc.vertical, sc.scroll], [false, ["a", "b", "c"]]);
  assert.deepEqual(X.swipeOptions({ config: { swipeStyle: "ADVANCED_VERTICAL" } }, "widget_1", "ds_1").scroll, [], "advanced with no list: a scroll of nothing");
  assert.deepEqual(X.scrollAt(0, 3), { index: 0, at: 0 });
  assert.deepEqual(X.scrollAt(150, 3), { index: 1, at: 50 });
  assert.deepEqual(X.scrollAt(300, 3), { index: 2, at: 100 }, "the end is the last layer swiped whole");
  assert.deepEqual(X.scrollAt(-5, 3), { index: 0, at: 0 });
  assert.deepEqual(X.scrollAt(10, 0), { index: -1, at: 0 });
});

test("a My Location follows the reader only when it says so, and zooms to its scale", () => {
  const all = [...X.TRACK_FIELDS];
  assert.deepEqual(X.myLocationOptions({ config: { watchLocation: true, zoomScale: 2500, highlightInfo: { showLocationAccuracy: false, symbolColor: "#007AC2" } } }),
    { follow: true, scale: 2500, accuracy: false, start: false, colour: "#007AC2", compass: false, zoom: true, mark: true, timeout: 15, track: null, fields: all, runtime: false, toolbar: false });
  assert.deepEqual(X.myLocationOptions({}), { follow: false, scale: 10000, accuracy: true, start: false, colour: "#007ac2", compass: false, zoom: true, mark: true, timeout: 15, track: null, fields: all, runtime: false, toolbar: false });
  assert.equal(X.myLocationOptions({ config: { showRuntimeLayers: true } }).runtime, true, "the track listed among the map's layers (step 61)");
});

test("a My Location's compass, zoom, mark, time-out and track (§5.35 step 35)", () => {
  const o = X.myLocationOptions({ config: { watchLocation: true, zoomToLocation: false, highlightLocation: false, timeOut: 400,
    highlightInfo: { showCompassOrientation: true }, selectedFields: ["OBJECTID", "location_timestamp", "speed", "Nonsense"],
    watchLocationSettings: { manualPathTracing: true, streaming: { type: "DISTANCE", unit: "FT", interval: 15 } } } });
  assert.deepEqual([o.compass, o.zoom, o.mark, o.timeout, o.fields], [true, false, false, 120, ["OBJECTID", "location_timestamp", "speed"]]);
  assert.ok(o.track.manual && o.track.by === "distance" && Math.abs(o.track.every - 4.572) < 1e-9, JSON.stringify(o.track));
  const byTime = X.myLocationOptions({ config: { watchLocation: true, watchLocationSettings: { streaming: { type: "TIME", unit: "S", interval: 2 } } } }).track;
  assert.deepEqual(byTime, { manual: false, by: "time", every: 2 });
  assert.equal(X.myLocationOptions({ config: { watchLocation: false, watchLocationSettings: { streaming: { type: "TIME", interval: 2 } } } }).track, null, "no track without following");
  const a = { lat: 39.95, lon: 32.86, at: 0 };
  assert.ok(X.trackTakes(o.track, null, a), "the first point always");
  assert.ok(!X.trackTakes(o.track, a, { lat: 39.95003, lon: 32.86, at: 1000 }), "3.3 m is short of 15 feet");
  assert.ok(X.trackTakes(o.track, a, { lat: 39.95005, lon: 32.86, at: 1000 }), "5.6 m is past it");
  assert.ok(!X.trackTakes(byTime, a, { ...a, at: 1999 }) && X.trackTakes(byTime, a, { ...a, at: 2000 }));
  assert.deepEqual(X.headingName(44), { name: "north-east", degrees: 44 });
  assert.deepEqual(X.headingName(-10), { name: "north", degrees: 350 });
  assert.deepEqual(X.headingName(359.6), { name: "north", degrees: 0 });
  assert.equal(X.headingName(NaN), null);
});

test("UTM where its value is known exactly: a zone's origin, its edge on the equator, and 45° on its meridian", () => {
  const o = X.toUtm(0, 3);
  assert.ok(o.zone === 31 && Math.abs(o.easting - 500000) < 1e-6 && Math.abs(o.northing) < 1e-6);
  const e = X.toUtm(0, 0, 31);
  assert.ok(Math.abs(e.easting - 166021.4431) < 0.001, String(e.easting));
  // The meridian arc to 45° on WGS 84 is 4,984,944.378 m; on the central meridian northing is that times 0.9996.
  const m = X.toUtm(45, 3);
  assert.ok(Math.abs(m.northing - 4984944.378 * 0.9996) < 0.01, String(m.northing));
  assert.equal(X.toUtm(-0.5, 3).northing > 9900000, true, "south of the equator, from the false northing");
  const g = X.toMgrs(38.8895, -77.0353);
  assert.equal(`${g.zone}${g.band}${g.square}`, "18SUJ", "the Washington Monument's square");
});

test("UTM and MGRS go there and back within a metre, north and south, east and west", () => {
  for (const [lat, lon] of [[39.9208, 32.8541], [-33.8568, 151.2153], [-54.8, -68.3], [0.0001, 0.0001], [83.5, 20], [-79.9, -179.9], [60, 5]]) {
    const u = X.toUtm(lat, lon);
    const [la, lo] = X.fromUtm(u.zone, u.north, u.easting, u.northing);
    assert.ok(Math.abs(la - lat) < 1e-8 && Math.abs(lo - lon) < 1e-8, `${lat},${lon} → ${la},${lo}`);
    const m = X.coordinateFormats(lat, lon).mgrs;
    const [ma, mo] = X.fromMgrs(m);
    // A reference to the metre: within two metres of the place, measured as metres.
    const dy = (ma - lat) * 111320, dx = (mo - lon) * 111320 * Math.cos(lat * Math.PI / 180);
    assert.ok(Math.hypot(dx, dy) < 2, `${m} → ${ma},${mo}`);
  }
  assert.equal(X.utmZone(60, 5), 32, "south-west Norway is zone 32");
  assert.equal(X.utmZone(78, 10), 33, "Svalbard");
  assert.equal(X.toUtm(85, 0), null, "the polar caps are UPS, not UTM");
});

test("the polar caps are UPS: the poles are ZAH and BAN, and every reference goes there and back within a metre (§5.35 step 34)", () => {
  assert.equal(X.coordinateFormats(90, 0).mgrs, "ZAH0000000000");
  assert.equal(X.coordinateFormats(-90, 0).mgrs, "BAN0000000000");
  assert.equal(X.toUps(84, 10), null, "84° N is still UTM");
  assert.equal(X.toUps(-80, 10), null, "and 80° S");
  const ups = X.toUps(84.5, 0);
  assert.ok(ups.letter === "Z" && ups.easting === 2000000 && Math.abs(ups.northing - 1388918.6) < 1, JSON.stringify(ups));
  for (const lat of [84.01, 87.3, 89.9, -80.01, -86.5, -89.9]) for (let lon = -179; lon < 180; lon += 17) {
    const u = X.toUps(lat, lon), back = X.fromUps(u.north, u.easting, u.northing);
    assert.ok(Math.abs(back[0] - lat) < 1e-9 && Math.abs(((back[1] - lon + 540) % 360) - 180) < 1e-9, `${lat},${lon}`);
    const m = X.coordinateFormats(lat, lon).mgrs, at = X.parseCoordinate(m);
    const dy = (at[0] - lat) * 111320, dx = ((at[1] - lon + 540) % 360 - 180) * 111320 * Math.cos(lat * Math.PI / 180);
    assert.ok(Math.hypot(dx, dy) < 1, `${m} → ${at}`);
  }
  assert.match(X.coordinateFormats(-85, 120).utm, /^B \d{7} \d{7}$/);
  assert.deepEqual(X.parseCoordinate("Z 2000000 2000000"), [90, 0]);
  assert.equal(X.parseCoordinate("Z 2000000 9000000"), null, "a UPS reference that lands outside the cap");
  assert.equal(X.parseCoordinate("ZDH"), null, "D is not a polar column");
});

test("a place in each notation", () => {
  const f = X.coordinateFormats(39.92080, 32.85410);
  assert.equal(f.dd, "39.92080° N, 32.85410° E");
  assert.equal(f.ddm, "39° 55.248′ N, 32° 51.246′ E");
  assert.equal(f.dms, "39° 55′ 14.9″ N, 32° 51′ 14.8″ E");
  assert.match(f.utm, /^36S \d{6} \d{7}$/);
  assert.match(f.mgrs, /^36S[A-Z]{2}\d{10}$/);
  assert.equal(f.usng.replace(/ /g, ""), f.mgrs);
  assert.equal(X.coordinateFormats(-12.5, -45.25).dd, "12.50000° S, 45.25000° W");
  assert.equal(X.coordinateFormats(10.999999, 0).dms.split(",")[0], "11° 0′ 0.0″ N", "a second that rounds to 60 carries");
});

test("what a reader types is read as latitude and longitude", () => {
  const near = (a, b) => a && Math.abs(a[0] - b[0]) < 1e-5 && Math.abs(a[1] - b[1]) < 1e-5;
  const ank = [39.9208, 32.8541];
  for (const s of ["39.9208, 32.8541", "39.9208,32.8541", "39.9208 32.8541", "39.9208N 32.8541E", "N39.9208 E32.8541",
    "32.8541E, 39.9208N", "39.9208; 32.8541", "39,9208; 32,8541", "39° 55.248′ N, 32° 51.246′ E", "39° 55′ 14.88″ N, 32° 51′ 14.76″ E",
    "39 55 14.88 N 32 51 14.76 E"]) assert.ok(near(X.parseCoordinate(s), ank), s);
  assert.ok(near(X.parseCoordinate("-33.8568, 151.2153"), [-33.8568, 151.2153]));
  assert.ok(near(X.parseCoordinate("33.8568S, 151.2153E"), [-33.8568, 151.2153]));
  const f = X.coordinateFormats(...ank);
  assert.ok(Math.abs(X.parseCoordinate(f.utm)[0] - ank[0]) < 2e-5);
  assert.ok(Math.abs(X.parseCoordinate(f.mgrs)[1] - ank[1]) < 2e-5);
  assert.ok(Math.abs(X.parseCoordinate(f.usng)[1] - ank[1]) < 2e-5);
  assert.ok(near(X.parseCoordinate("18S UJ 23487 06483"), [38.88948, -77.03528]) || Math.abs(X.parseCoordinate("18S UJ 23487 06483")[0] - 38.889484) < 3e-5);
  for (const bad of ["", "hello", "91, 10", "10, 181", "39 61 0 N, 32 0 0 E", "1 2 3"]) assert.equal(X.parseCoordinate(bad), null, bad);
});

test("a Coordinate Conversion shows the notations it enables, in its order, with an author's labels and patterns", () => {
  const o = X.conversionOptions({ config: { generalSettings: { zoomScale: 5000 }, outputSettings: [
    { name: "dms", enabled: true, label: "DMS", defaultPattern: "Y° A' B\"N, X° C' D\"E", currentPattern: "Y° A' B\"N, X° C' D\"E", isCustom: false },
    { name: "address", enabled: true, label: "Adresse", defaultPattern: "", currentPattern: "" }, { name: "dd", enabled: false },
    { name: "xy", enabled: true, label: "Google Maps", defaultPattern: "X°, Y°", currentPattern: "Y, X", isCustom: true }, { name: "mgrs", enabled: true }],
    inputSettings: { defaultCoordinate: "xy" }, addressSettings: { minCandidateScore: 140, maxSuggestions: 3, displayFullAddress: true } } });
  assert.deepEqual([o.formats, o.scale, o.input], [["dms", "address", "xy", "mgrs"], 5000, "xy"]);
  assert.deepEqual(o.labels, { address: "Adresse", xy: "Google Maps" }, "a label that is the builder's default is said in the reader's language");
  assert.deepEqual(o.patterns, { xy: "Y, X" }, "a default pattern keeps Studio's notation");
  assert.deepEqual(o.address, { full: true, score: 100, most: 3 });
  const d = X.conversionOptions({});
  assert.deepEqual([d.formats, d.scale, d.input, d.address], [["dd", "dms", "utm", "mgrs"], 50000, "dd", { full: false, score: 100, most: 6 }]);
});

test("an author's pattern puts each part where its letter is, and leaves the author's own words alone", () => {
  const p = (n, pat, lat = 39.9208, lon = 32.8541) => X.coordinatePattern(n, pat, lat, lon);
  assert.equal(p("dd", "Y°\u200eN, X°\u200eE", -12.5, -45.25), "12.50000°S, 45.25000°W", "hemisphere letters, and the marks taken out");
  assert.equal(p("xy", "Y, X", -12.5, -45.25), "-12.50000, -45.25000", "no hemisphere letter: signed");
  assert.equal(p("xy", "https://maps.google.com/maps?q=&layer=c&cbll=Y,X&cbp=11,0,0,0,0"), "https://maps.google.com/maps?q=&layer=c&cbll=39.92080,32.85410&cbp=11,0,0,0,0");
  assert.equal(p("dms", "X°C' D\"E, Y°A' B\"N"), "32°51' 14.8\"E, 39°55' 14.9\"N");
  assert.equal(p("dms", "Y° A' B\"Nord, X° C' D\"Est"), "39° 55' 14.9\"Nord, 32° 51' 14.8\"Est", "Nord is a word");
  assert.equal(p("mgrs", "ZSXY"), X.coordinateFormats(39.9208, 32.8541).mgrs, "letters run together are each a part");
  assert.equal(p("ddm", "Y° A'N X° B'E", 10.9999999, 0), "11° 0.000'N 0° 0.000'E", "a minute that rounds to 60 carries");
  assert.match(p("utm", "ZB X Y", 89, 0), /^Z 2000000 1888\d{3}$/, "UPS where UTM ends");
  assert.equal(p("address", "anything"), null);
  assert.deepEqual(X.coordinateFormats(39.9208, 32.8541, "en", { xy: "Y, X" }).xy, "39.92080, 32.85410");
  assert.equal(X.coordinateFormats(39.9208, 32.8541).xy, "32.85410, 39.92080", "xy is longitude and latitude");
  assert.deepEqual(X.parseCoordinate("32.8541, 39.9208", true), [39.9208, 32.8541], "longitude first where the widget reads xy");
  assert.deepEqual(X.parseCoordinate("32.8541E, 39.9208N", false), [39.9208, 32.8541], "the hemispheres say which is which");
});

test("two latitudes, or two longitudes, are not a place", () => {
  assert.equal(X.parseCoordinate("39 N 32 N"), null);
  assert.equal(X.parseCoordinate("39E, 32W"), null);
});

test("an Add Data offers the ways and scopes it names; Living Atlas is not one here", () => {
  const o = X.addDataOptions({ config: { disableAddByUrl: true, placeholderText: "Nothing yet", itemCategoriesInfo: [
    { id: "MY_CONTENT", type: "MY_CONTENT", enabled: true, customLabel: "" }, { id: "LIVING_ATLAS", type: "LIVING_ATLAS", enabled: true },
    { id: "PUBLIC", type: "PUBLIC", enabled: false }, { id: "CURATED_1", type: "CURATED", enabled: true, customLabel: "Census", curatedFilter: "owner:census" }] } });
  assert.deepEqual(o, { search: true, url: false, file: true, livingAtlas: true, placeholder: "Nothing yet",
    rename: true, exports: ["CSV", "GeoJSON", "KML", "JSON"], toItem: true, types: ["Feature Service", "GeoJson", "CSV", "KML"],
    scopes: [{ id: "MY_CONTENT", type: "MY_CONTENT", label: "", filter: "" }, { id: "CURATED_1", type: "CURATED", label: "Census", filter: "owner:census" }] });
  assert.deepEqual(X.addDataOptions({}).scopes.map(s => s.type), ["MY_CONTENT", "MY_GROUP", "MY_ORGANIZATION", "PUBLIC"]);
});

test("Add Data searches the layer types it can draw, in the scope chosen", () => {
  const me = { username: "ann", orgId: "ORG1", groups: [{ id: "g1" }, { id: "g2" }] };
  assert.equal(X.addDataQuery({ type: "MY_CONTENT" }, "roads", me), '(type:"Feature Service" OR type:"GeoJson" OR type:"CSV" OR type:"KML") owner:ann roads');
  assert.match(X.addDataQuery({ type: "MY_GROUP" }, "", me), /\(group:g1 OR group:g2\)$/);
  assert.match(X.addDataQuery({ type: "MY_ORGANIZATION" }, 'a "b" (c)', me), /orgid:ORG1 a b c$/);
  assert.match(X.addDataQuery({ type: "CURATED", filter: "tags:x" }, "", me), /\(tags:x\)$/);
  assert.equal(X.addDataQuery({ type: "MY_GROUP" }, "", { username: "ann" }), null, "no groups, nothing to search");
});

test("Add Data tells this server's layers, services and files from addresses elsewhere", () => {
  const o = "https://gis.example";
  assert.deepEqual(X.addDataUrl("https://gis.example/rest/services/a/FeatureServer/0/", o), { kind: "layer", url: "https://gis.example/rest/services/a/FeatureServer/0" });
  assert.equal(X.addDataUrl("/rest/services/a/MapServer", o).kind, "service");
  assert.equal(X.addDataUrl("https://gis.example/files/x.GeoJSON", o).kind, "geojson");
  assert.equal(X.addDataUrl("https://gis.example/files/x.csv?y=1", o).kind, "csv");
  assert.equal(X.addDataUrl("https://other.example/rest/services/a/FeatureServer/0", o).kind, "elsewhere");
  assert.equal(X.addDataUrl("ftp://gis.example/x.csv", o).kind, "invalid");
  assert.equal(X.addDataUrl("", o).kind, "invalid");
  assert.equal(X.addDataUrl("https://gis.example/page.html", o).kind, "unknown");
});

test("a CSV's points are found by its column names, its separator by its header", () => {
  const a = X.csvPoints('name,Latitude,Longitude,pop\n"Ankara, centre",39.92,32.85,5000000\nnowhere,,,\nİzmir,38.42,27.14,"4,3"\n');
  assert.equal(a.lat, "Latitude"); assert.equal(a.rows.length, 2); assert.equal(a.skipped, 1);
  assert.deepEqual(a.rows[0], { lon: 32.85, lat: 39.92, attrs: { name: "Ankara, centre", Latitude: 39.92, Longitude: 32.85, pop: 5000000 } });
  const b = X.csvPoints("ad;enlem;boylam\r\nKızılay;39,92;32,85\r\n");
  assert.deepEqual([b.rows[0].lat, b.rows[0].lon, b.rows[0].attrs.ad], [39.92, 32.85, "Kızılay"]);
  assert.equal(X.csvPoints("a,b\n1,2\n"), null, "no latitude column");
  assert.equal(X.csvPoints("lat,lon\n95,10\n").rows.length, 0, "out of range is skipped");
});

test("a Directions reads its route utility, units and preset stops", () => {
  const exp = { utilities: { utility_2: { id: "utility_2", type: "ROUTING", url: "https://route.arcgis.com/arcgis/rest/services/World/Route/NAServer/Route_World", source: "org" } } };
  const o = X.directionsOptions({ config: { unit: "imperial", routeConfig: { useUtility: { utilityId: "utility_2" }, presetStart: { x: 32.8, y: 39.9, name: "Home" }, presetEnd: null } } }, exp);
  assert.deepEqual(o, { utility: { id: "utility_2", url: "https://route.arcgis.com/arcgis/rest/services/World/Route/NAServer/Route_World", org: true }, imperial: true,
    start: { x: 32.8, y: 39.9, name: "Home" }, end: null, barriers: [], sources: [], suggestions: 6, hint: "", myLocation: false, runtime: false });
  assert.deepEqual(X.directionsOptions({}, {}), { utility: null, imperial: false, start: null, end: null, barriers: [], sources: [], suggestions: 6, hint: "", myLocation: false, runtime: false });
  // The survey's preset stops are in Web Mercator under `geometry` (step 31), and its barriers a list by map.
  const g = X.directionsOptions({ config: { routeConfig: { presetStart: { name: "A", geometry: { spatialReference: { latestWkid: 3857, wkid: 102100 }, x: 3653423.3, y: 4852834.1 } },
    presetEnd: { name: "B", geometry: { x: 1e12, y: 0, spatialReference: { wkid: 102100 } } }, barrierLayers: { "w-ds1": ["w-ds1-a", "w-ds1-b"], "w-ds2": ["w-ds1-a"] } } } }, {});
  assert.equal(g.start.name, "A");
  assert.ok(Math.abs(g.start.x - 32.82) < 0.01 && Math.abs(g.start.y - 39.91) < 0.01, JSON.stringify(g.start));
  assert.equal(g.end, null, "a point off the world is no stop");
  assert.deepEqual(g.barriers, ["w-ds1-a", "w-ds1-b"]);
});

test("a Directions looks a stop up in the sources it names: a layer's fields, or the organisation's geocoder", () => {
  const use = { dataSourceId: "ds_1-a", mainDataSourceId: "ds_1-a", rootDataSourceId: "ds_1" };
  const o = X.directionsSearch({ searchConfig: { generalConfig: { hint: "Street, number" }, suggestionConfig: { maxSuggestions: 200, isUseCurrentLoation: true },
    dataConfig: [{ searchServiceType: "GeocodeService", label: "World", useUtility: { utilityId: "utility_1" } },
      { searchServiceType: "FeatureService", label: "Depots", useDataSource: use, searchExact: false, searchInCurrentMapExtent: true,
        searchFields: [{ name: "NAME", type: "STRING" }, { name: "CODE", esriType: "esriFieldTypeInteger" }, { name: "bad name; drop", type: "STRING" }],
        displayFields: [{ name: "NAME", type: "STRING", alias: "Name" }] },
      { searchServiceType: "FeatureService", label: "No fields", useDataSource: use, searchFields: [] },
      { searchServiceType: "GeocodeService", label: "Second geocoder" }] } });
  assert.deepEqual(o.sources.map(s => [s.kind, s.label]), [["geocoder", "World"], ["layer", "Depots"]], "a layer with no field to search is dropped, and one geocoder stands for all");
  assert.deepEqual(o.sources[1].fields.map(f => [f.name, f.text, f.number]), [["NAME", true, false], ["CODE", false, true]], "a field not named as a column is not used");
  assert.deepEqual([o.suggestions, o.hint, o.myLocation, o.sources[1].inExtent], [20, "Street, number", true, true]);
  const layer = o.sources[1];
  assert.equal(X.directionsWhere(layer, "o'Neil"), "UPPER(NAME) LIKE '%O''NEIL%'");
  assert.equal(X.directionsWhere(layer, "42"), "UPPER(NAME) LIKE '%42%' OR CODE = 42");
  assert.equal(X.directionsWhere({ ...layer, exact: true }, "Depot 7"), "UPPER(NAME) = 'DEPOT 7'");
  assert.equal(X.directionsWhere(layer, "%_"), "", "only wildcards: nothing to look for");
  assert.equal(X.geocoderUrl([{ url: "https://photon.example/GeocodeServer" }, { url: "https://gis.example/rest/services/Locators/addr/GeocodeServer/" }], "https://gis.example"),
    "https://gis.example/rest/services/Locators/addr/GeocodeServer", "the first on this server, so the token goes nowhere else");
  assert.equal(X.geocoderUrl(undefined, "https://gis.example"), null);
});

test("a Directions solves with its own server's route layer, else the organisation's", () => {
  const o = "https://gis.example", helper = "https://gis.example/rest/services/Network/streets/NAServer/Route";
  assert.equal(X.routeServiceUrl({ url: "https://gis.example/rest/services/Network/other/NAServer/Route/solve", org: false }, helper, o), "https://gis.example/rest/services/Network/other/NAServer/Route");
  assert.equal(X.routeServiceUrl({ url: "https://route.arcgis.com/arcgis/rest/services/World/Route/NAServer/Route_World", org: true }, helper, o), helper);
  assert.equal(X.routeServiceUrl({ url: "https://gis.example/rest/services/Network/other/NAServer/Route", org: true }, helper, o), helper, "the organisation's is a role, not a server");
  assert.equal(X.routeServiceUrl(null, null, o), null);
  assert.equal(X.routeServiceUrl(null, "https://elsewhere.example/NAServer/Route", o), null);
});

test("a route's stops are named points, two at least", () => {
  assert.equal(X.routeStops([{ x: 1, y: 2 }]), null);
  const s = X.routeStops([{ x: 32.8, y: 39.9, name: "A" }, { x: NaN, y: 1 }, { x: 32.9, y: 39.95 }]);
  assert.deepEqual(s.features.map(f => [f.geometry.x, f.attributes.Name]), [[32.8, "A"], [32.9, "Stop 2"]]);
});

test("a solved route is read as its length, time and steps", () => {
  const r = X.routeSteps({ routes: { features: [{ attributes: { Total_Kilometers: 7.86, Total_Minutes: 11.8 }, geometry: { paths: [[[0, 0], [1, 1]]] } }] },
    directions: [{ features: [{ attributes: { text: "Start at A", length: 0, time: 0, maneuverType: "esriDMTDepart" } },
      { attributes: { text: "Turn right on 4. Cadde", length: 1.2, time: 1.5, maneuverType: "esriDMTTurnRight" }, geometry: { paths: [[[0, 0], [0, 1]]] } }] }] });
  assert.equal(r.km, 7.86); assert.equal(r.minutes, 11.8); assert.equal(r.steps.length, 2);
  assert.deepEqual(r.steps[1], { text: "Turn right on 4. Cadde", km: 1.2, minutes: 1.5, maneuver: "esriDMTTurnRight", paths: [[[0, 0], [0, 1]]] });
  assert.equal(X.routeSteps({}), null);
  assert.ok(X.ROUTE_SENTENCES.includes("Go northwest on {0}"));
});

test("a step's street is set apart, so it reads whole in Arabic", () => {
  assert.equal(X.routeSentence("Turn right on 4. Cadde"), "Turn right on \u20664. Cadde\u2069");
  assert.equal(X.routeSentence("Start at \u206639.93° N\u2069"), "Start at \u206639.93° N\u2069");
  assert.equal(X.routeSentence("Sağa dönün: 4. Cadde"), "Sağa dönün: 4. Cadde", "a sentence it does not know is kept");
});

test("a stop between is arrived at and left", () => {
  const leg = (text, m) => ({ attributes: { text, length: 0, time: 0, maneuverType: m } });
  const r = X.routeSteps({ routes: { features: [{ attributes: { Total_Kilometers: 1, Total_Minutes: 1 }, geometry: { paths: [] } }] },
    directions: [{ features: [leg("Start at A", "esriDMTDepart"), leg("Finish at B", "esriDMTStop"), leg("Start at B", "esriDMTDepart"), leg("Finish at C", "esriDMTStop")] }] });
  assert.deepEqual(r.steps.map(s => s.text), ["Start at A", "Arrive at B", "Leave B", "Finish at C"]);
  assert.equal(X.routeSentence("Leave B"), "Leave ⁦B⁩");
});

test("an Edit reads its layers, what each allows and the fields it shows", () => {
  const w = { config: { editMode: "GEOMETRY", description: "Report a pothole", layersConfig: [
    { id: "L1", name: "Potholes", useDataSource: { dataSourceId: "ds-1" }, addRecords: true, deleteRecords: true, updateRecords: true, updateAttributes: true, updateGeometries: false,
      groupedFields: [{ name: "kind", editable: true }, { name: "g", children: [{ name: "depth" }, { name: "note", editable: false }] }] },
    { useDataSource: { dataSourceId: "ds-2" }, showFields: [{ jimuName: "name" }] },
    { name: "no source" },
  ] } };
  const o = X.editOptions(w);
  assert.equal(o.mode, "geometry"); assert.equal(o.description, "Report a pothole"); assert.equal(o.layers.length, 2);
  assert.deepEqual(o.layers[0], { id: "L1", name: "Potholes", use: { dataSourceId: "ds-1" }, honor: "webmap", add: true, update: true, attributes: true, geometry: false,
    delete: true, fields: ["kind", "depth", "note"], locked: ["note"] });
  assert.deepEqual([o.layers[1].add, o.layers[1].update, o.layers[1].delete, o.layers[1].fields], [true, true, false, ["name"]], "flags it does not write");
  assert.equal(X.editOptions({ config: { editMode: "ATTRIBUTE" } }).mode, "attribute");
  assert.equal(X.editOptions({ config: { layersConfig: [{ useDataSource: {}, updateAttributes: false, updateGeometries: false }] } }).layers[0].update, false);
});

test("a layer's capabilities say what this reader may do there", () => {
  assert.deepEqual(X.editCapabilities({ capabilities: "Create,Delete,Query,Update,Editing" }), { add: true, update: true, delete: true, geometry: true });
  assert.deepEqual(X.editCapabilities({ capabilities: "Query,Editing" }), { add: true, update: true, delete: true, geometry: true });
  assert.deepEqual(X.editCapabilities({ capabilities: "Create,Query,Editing" }), { add: true, update: false, delete: false, geometry: false });
  assert.deepEqual(X.editCapabilities({ capabilities: "Query" }), { add: false, update: false, delete: false, geometry: false });
  assert.equal(X.editCapabilities({ capabilities: "Update", allowGeometryUpdates: false }).geometry, false);
});

test("an Edit's form shows the fields that may be edited, in its order", () => {
  const info = { objectIdField: "objectid", globalIdField: "gid", editFieldsInfo: { editorField: "editor" }, fields: [
    { name: "objectid", type: "esriFieldTypeOID" }, { name: "gid", type: "esriFieldTypeGlobalID" }, { name: "editor", type: "esriFieldTypeString" },
    { name: "name", alias: "Name", type: "esriFieldTypeString", length: 20, nullable: false },
    { name: "kind", type: "esriFieldTypeSmallInteger", domain: { type: "codedValue", codedValues: [{ code: 1, name: "Small" }, { code: 2, name: "Large" }] } },
    { name: "depth", type: "esriFieldTypeDouble", domain: { type: "range", range: [0, 100] } },
    { name: "seen", type: "esriFieldTypeDate" }, { name: "Shape_Length", type: "esriFieldTypeDouble" },
    { name: "locked", type: "esriFieldTypeString", editable: false }, { name: "blob", type: "esriFieldTypeBlob" },
  ] };
  const all = X.editableFields(info);
  assert.deepEqual(all.map(f => [f.name, f.kind]), [["name", "text"], ["kind", "coded"], ["depth", "number"], ["seen", "date"]]);
  assert.deepEqual([all[0].alias, all[0].required, all[0].length], ["Name", true, 20]);
  assert.deepEqual(all[2].range, [0, 100]);
  assert.deepEqual(X.editableFields(info, ["SEEN", "name", "missing", "objectid"], ["name"]).map(f => [f.name, f.readOnly]), [["seen", false], ["name", true]]);
  assert.deepEqual(X.editableFields(null), []);
});

test("a control's text is read as its field's value, or said why not", () => {
  const f = (type, extra = {}) => ({ name: "f", alias: "F", kind: type, type, required: false, length: 0, codes: null, range: null, ...extra });
  assert.deepEqual(X.readFieldValue(f("integer"), " 42 "), { value: 42 });
  assert.deepEqual(X.readFieldValue(f("integer"), "4.2"), { error: "Enter a whole number.", args: [] });
  assert.deepEqual(X.readFieldValue(f("number"), "3,5"), { value: 3.5 });
  assert.deepEqual(X.readFieldValue(f("number"), "abc"), { error: "Enter a number.", args: [] });
  assert.deepEqual(X.readFieldValue(f("number", { range: [0, 10] }), "11"), { error: "Enter a value from {0} to {1}.", args: [0, 10] });
  assert.deepEqual(X.readFieldValue(f("text", { length: 3 }), "abcd"), { error: "Enter at most {0} characters.", args: [3] });
  assert.deepEqual(X.readFieldValue(f("text"), ""), { value: null });
  assert.deepEqual(X.readFieldValue(f("text", { required: true }), "  "), { error: "Fill this in.", args: [] });
  assert.deepEqual(X.readFieldValue(f("date"), "2026-12-17"), { value: Date.UTC(2026, 11, 17) });
  assert.deepEqual(X.readFieldValue(f("date"), "2026-02-30"), { error: "Enter a date.", args: [] });
  const coded = { ...f("integer"), kind: "coded", codes: [{ code: 1, name: "Small" }] };
  assert.deepEqual(X.readFieldValue(coded, "1"), { value: 1 });
  assert.deepEqual(X.readFieldValue(coded, "9"), { error: "Choose one of the listed values.", args: [] });
  assert.equal(X.fieldText(f("date"), Date.UTC(2026, 11, 17)), "2026-12-17");
  assert.equal(X.fieldText(f("text"), null), "");
});

test("an Elevation Profile reads its ground, units, statistics and switches under the map's data source", () => {
  const stat = (name, enabled = true) => ({ name, label: name, enabled });
  const w = { config: { activeDataSource: "ds1", generalSettings: { allowExport: false, showAxisTitles: true, showGridAxis: true },
    configInfo: { ds1: { elevationLayersSettings: { groundLayerId: "g2", linearUnit: "", elevationUnit: "",
      addedElevationLayers: [{ id: "g1", label: "Other", elevationLayerUrl: "https://x/ImageServer" },
        { id: "g2", label: "Terrain3D", elevationLayerUrl: "https://elevation3d.arcgis.com/arcgis/rest/services/WorldElevation3D/Terrain3D/ImageServer",
          displayStatistics: true, selectedStatistics: [stat("avgElevation"), stat("maxDistance"), stat("elevationGain", false)], style: { lineColor: "#b54900" } }] } } } } };
  const o = X.elevationOptions(w, "ds1");
  assert.equal(o.ground.label, "Terrain3D");
  assert.deepEqual(o.stats, ["maxDistance", "avgElevation"], "in the widget's order, the enabled ones");
  assert.deepEqual([o.imperial, o.allowExport, o.axisTitles, o.grid, o.colour], [false, false, true, true, "#b54900"]);
  const old = X.elevationOptions({ config: { configInfo: { a: { profileChartSettings: { elevationLayerURL: "https://h/ImageServer", linearUnit: "miles", groundColor: "#123456" } } } } }, "zz");
  assert.deepEqual([old.ground.url, old.imperial, old.colour, old.stats.length], ["https://h/ImageServer", true, "#123456", 10]);
  assert.equal(X.elevationOptions({}, "a").ground, null);
});

test("a profile samples its own server's ground, else the organisation's surface", () => {
  const o = "https://gis.example", mine = "https://gis.example/rest/services/hosted/dem/ImageServer";
  assert.equal(X.groundServiceUrl({ url: mine + "/" }, null, o), mine);
  assert.equal(X.groundServiceUrl({ url: "https://elevation3d.arcgis.com/arcgis/rest/services/WorldElevation3D/Terrain3D/ImageServer" }, mine, o), mine);
  assert.equal(X.groundServiceUrl(null, "https://elsewhere.example/ImageServer", o), null);
  assert.equal(X.groundServiceUrl({ url: "https://gis.example/rest/services/x/MapServer" }, null, o), null);
});

test("samples along a line are read as distance and elevation", () => {
  const s = (id, x, y, value) => ({ locationId: id, location: { x, y }, value });
  const p = X.profileOf({ samples: [s(1, 32.01, 39.9, "910"), s(0, 32.0, 39.9, "900.5"), s(2, 32.02, 39.9, "NoData"), s(3, 32.03, 39.9, "905 1")] });
  assert.equal(p.length, 4, "a sample off the surface is kept");
  assert.deepEqual(p.map(x => x.z), [900.5, 910, null, 905]);
  assert.ok(Math.abs(p[1].d - X.geodesicMetres([32.0, 39.9], [32.01, 39.9])) < 1e-6);
  assert.ok(Math.abs(p[3].d - 3 * p[1].d) < 1);
  assert.ok(Math.abs(X.geodesicMetres([0, 0], [1, 0]) - 111195) < 1);
});

test("a profile's statistics", () => {
  const st = X.profileStats([{ d: 0, z: 100 }, { d: 100, z: 200 }, { d: 200, z: 150 }, { d: 300, z: 150 }]);
  assert.equal(st.maxDistance, 300); assert.equal(st.minElevation, 100); assert.equal(st.maxElevation, 200);
  assert.equal(st.elevationGain, 100); assert.equal(st.elevationLoss, 50);
  assert.ok(Math.abs(st.avgElevation - (150 * 100 + 175 * 100 + 150 * 100) / 300) < 1e-9);
  assert.ok(Math.abs(st.maxPositiveSlope - 45) < 1e-9);
  assert.ok(Math.abs(st.maxNegativeSlope - Math.atan(0.5) * 180 / Math.PI) < 1e-9);
  assert.equal(X.profileStats([{ d: 0, z: 1 }]), null);
  assert.equal(st.covered, 300);
});

test("a line partly off the surface keeps its length, and its statistics are read from the part on it", () => {
  const st = X.profileStats([{ d: 0, z: 100 }, { d: 100, z: 200 }, { d: 200, z: null }, { d: 300, z: null }, { d: 400, z: 50 }]);
  assert.equal(st.maxDistance, 400, "the whole line");
  assert.equal(st.covered, 100, "only the stretch with elevations at both ends");
  assert.equal(st.elevationGain, 100); assert.equal(st.elevationLoss, 0, "no descent is read across the gap");
  assert.equal(st.minElevation, 50); assert.equal(st.avgElevation, 150);
  assert.equal(X.profileStats([{ d: 0, z: null }, { d: 100, z: 5 }]), null, "one sample on the surface is no profile");
  assert.ok(X.profileCsv([{ d: 0, z: null, x: 1, y: 2 }], false).endsWith("0.0000,,1.000000,2.000000\r\n"));
});

test("axis ticks are round numbers, and a profile writes as CSV", () => {
  assert.deepEqual(X.niceTicks(0, 1000, 4), [0, 250, 500, 750, 1000]);
  assert.deepEqual(X.niceTicks(853, 1097, 5), [900, 950, 1000, 1050]);
  assert.equal(X.profileCsv([{ d: 1500, z: 900.123, x: 32.5, y: 39.9 }], false), "distance_km,elevation_m,longitude,latitude\r\n1.5000,900.12,32.500000,39.900000\r\n");
  assert.ok(X.profileCsv([{ d: 1609.344, z: 304.8, x: 0, y: 0 }], true).includes("1.0000,1000.00"));
});

// ------------------------------------------------------------------------------------------- Survey123 (format §5.25)

const FORM = "0123456789abcdef0123456789abcdef";

test("a Survey123's options read every observed shape, the older and the odd ones too", () => {
  const plain = X.surveyOptions({ config: { surveyItemId: FORM, portalUrl: "", embeds: ["fullScreen", "onSubmitted"], hides: ["navbar", "footer", "theme"], mode: "new" } });
  assert.deepEqual(plain, { formId: FORM, portalUrl: "", mode: "new", hide: ["navbar", "footer", "theme"], mapping: [], fullScreen: true, onSubmitted: true, linked: false, use: null, title: "" });
  const embeds = X.surveyOptions({ config: { surveyItemId: FORM, embeds: ["onSubmitted"] } });
  assert.deepEqual([embeds.fullScreen, embeds.onSubmitted], [false, true], "a list of embeds gets what it names (step 82)");
  assert.deepEqual([X.surveyOptions({ config: { surveyItemId: FORM } }).fullScreen, X.surveyOptions({ config: { surveyItemId: FORM, embeds: [] } }).onSubmitted], [true, false], "none named: both; an empty list: neither");
  // No mode at all (2 of 20), an empty mapping with the link off, and the older copy of the survey.
  const older = X.surveyOptions({ config: { surveyItemId: "", hides: ["header", "Navbar", "navbar", "nonsense"], fieldQuestionMapping: [], activeLinkData: false,
    selectedSurvey: { id: FORM, value: FORM, title: "Feedback", label: "Feedback" } } });
  assert.equal(older.formId, FORM, "the older copy's id where surveyItemId is empty");
  assert.equal(older.mode, "new");
  assert.deepEqual(older.hide, ["header", "navbar"], "known parts once each, in lower case");
  assert.equal(older.title, "Feedback");
  assert.equal(X.surveyOptions({ config: { surveyItemId: FORM, mode: "copy" } }).mode, "new", "a mode this page does not know");
  assert.equal(X.surveyOptions({ config: { surveyItemId: FORM, mode: "Edit" } }).mode, "edit");
  assert.equal(X.surveyOptions({}).formId, "");
  assert.equal(X.surveyOptions({ config: { selectedSurvey: null, hides: "navbar", fieldQuestionMapping: null } }).hide.length, 0);
});

test("a Survey123's mapping and the layer it follows: its data source, else the map layer the older shape names", () => {
  const linked = X.surveyOptions({ useDataSources: [], useMapWidgetIds: ["widget_1"], config: { surveyItemId: FORM, mode: "new", activeLinkData: true,
    fieldQuestionMapping: [{ field: "Name", question: "company" }, { field: "Permit", question: "permit" }, { field: "", question: "x" }, "odd", { field: "Other", question: "company" }],
    layerViewInfo: { jimuMapViewId: "widget_1-dataSource_1", jimuLayerId: "dataSource_1-layer-3", datasourceId: "dataSource_1-layer-3", rootDatasourceId: "dataSource_1" } } });
  assert.deepEqual(linked.mapping, [{ field: "Name", question: "company" }, { field: "Permit", question: "permit" }], "a question once, the first pair kept");
  assert.equal(linked.linked, true);
  assert.deepEqual(linked.use, { dataSourceId: "dataSource_1-layer-3", mainDataSourceId: "dataSource_1-layer-3", rootDataSourceId: "dataSource_1" });
  const own = X.surveyOptions({ useDataSources: [{ dataSourceId: "ds-2", mainDataSourceId: "ds-2", rootDataSourceId: "ds" }],
    config: { surveyItemId: FORM, fieldQuestionMapping: [{ field: "A", question: "a" }], activeLinkData: false, layerViewInfo: { datasourceId: "other" } } });
  assert.equal(own.use.dataSourceId, "ds-2", "the widget's own data source wins");
  assert.equal(own.linked, false, "a mapping switched off is not used");
  assert.equal(X.surveyOptions({ config: { surveyItemId: FORM, fieldQuestionMapping: [{ field: "A", question: "a" }] } }).linked, true, "on unless it says false");
});

test("where a Survey123's form is: none chosen, another portal's, or this server's to ask", () => {
  const at = "https://gis.example.org";
  assert.equal(X.surveyWhere({ formId: "" }, at), "none");
  assert.equal(X.surveyWhere({ formId: FORM, portalUrl: "" }, at), "ask");
  assert.equal(X.surveyWhere({ formId: FORM.toUpperCase(), portalUrl: "https://gis.example.org/portal" }, at), "ask", "this server named as the portal");
  assert.equal(X.surveyWhere({ formId: FORM, portalUrl: "https://www.arcgis.com" }, at), "elsewhere");
  assert.equal(X.surveyWhere({ formId: "survey-1", portalUrl: "" }, at), "elsewhere", "not an item id of this server's kind");
  assert.equal(X.surveyWhere({ formId: FORM, portalUrl: "http://[bad" }, at), "elsewhere");
});

test("a Survey123's address: a new response, or the selected record to change or read, with what it hides", () => {
  const read = url => { const u = new URL(url, "https://h"); return { path: u.pathname, q: Object.fromEntries(u.searchParams) }; };
  const o = { formId: FORM.toUpperCase(), mode: "new", hide: ["navbar", "theme"], mapping: [], linked: false };
  assert.equal(X.surveyUrl(o), `/forms/${FORM}?hide=navbar,theme`, "the id in lower case; hide= as the fill page reads it");
  assert.equal(X.surveyUrl({ ...o, hide: [] }), `/forms/${FORM}`);
  assert.equal(X.surveyUrl({ ...o, formId: "survey-1" }), null, "not this server's");
  const edit = { ...o, mode: "edit", hide: [] };
  assert.equal(X.surveyUrl(edit, null), null, "no record selected: no form to open");
  assert.deepEqual(read(X.surveyUrl(edit, { objectId: 42 })).q, { mode: "edit", objectId: "42" });
  assert.deepEqual(read(X.surveyUrl({ ...edit, mode: "view" }, { objectId: "7", globalId: "abcdef01-2345-6789-abcd-ef0123456789" })).q,
    { mode: "view", globalId: "{ABCDEF01-2345-6789-ABCD-EF0123456789}" }, "the GlobalID wins, written as the page writes it");
  assert.equal(X.surveyUrl(edit, { objectId: "1; drop" }), null, "an id that is not a whole number");
  assert.equal(X.surveyUrl(edit, { objectId: 3, attributes: { a: "x" } }).includes("field:"), false, "a record opened keeps its own answers");
});

test("a new response is filled from the selected record's mapped fields, encoded", () => {
  const o = { formId: FORM, mode: "new", hide: ["header"], linked: true,
    mapping: [{ field: "Company_name", question: "company" }, { field: "Permit", question: "permit" }, { field: "Missing", question: "gone" }, { field: "Empty", question: "empty" }] };
  const url = X.surveyUrl(o, { objectId: 1, attributes: { COMPANY_NAME: "Water & Sons, Ltd.", Permit: 120, Empty: "" } });
  assert.ok(url.startsWith(`/forms/${FORM}?`));
  const q = new URL(url, "https://h").searchParams;
  assert.equal(q.get("field:company"), "Water & Sons, Ltd.", "the field found in another case, its value encoded");
  assert.equal(q.get("field:permit"), "120");
  assert.equal(q.has("field:gone"), false);
  assert.equal(q.has("field:empty"), false);
  assert.equal(q.get("hide"), "header");
  assert.equal(q.has("mode"), false, "a new response says no mode");
  assert.equal(X.surveyUrl({ ...o, linked: false }, { objectId: 1, attributes: { Permit: 1 } }), `/forms/${FORM}?hide=header`, "a mapping switched off fills nothing");
  assert.equal(X.surveyUrl(o, null), `/forms/${FORM}?hide=header`, "nothing selected: an empty response");
});

test("a form's questions a mapping may fill, and whether a layer is the form's own", () => {
  const client = { title: "T", form: { defaultLanguage: "en", root: { body: [
    { kind: "question", name: "company", type: "text", labels: { en: "<b>Company</b>" } },
    { kind: "question", name: "intro", type: "note", labels: { en: "Read me" } },
    { kind: "group", name: "g", body: [{ kind: "question", name: "permit", type: "integer", labels: {} }] },
    { kind: "repeat", name: "visits", body: [{ kind: "question", name: "when", type: "date", labels: { en: "When" } }] },
  ] } } };
  assert.deepEqual(X.surveyQuestions(client), [{ name: "company", label: "Company", type: "text" }, { name: "permit", label: "permit", type: "integer" }]);
  assert.deepEqual(X.surveyQuestions(null), []);
  const pub = { layers: [{ repeat: "visits", url: "/rest/services/F/FeatureServer/1" },
    { repeat: "", url: "/rest/services/Hosted/F/FeatureServer/0", inboxUrl: "https://h/rest/services/Hosted/F_inbox/FeatureServer/0" }] };
  assert.equal(X.surveyLayerMatches(pub, "https://h/rest/services/hosted/f/FeatureServer/0/", "https://h"), true);
  assert.equal(X.surveyLayerMatches(pub, "/rest/services/Hosted/F_inbox/FeatureServer/0?token=x", "https://h"), true, "the Inbox's view");
  assert.equal(X.surveyLayerMatches(pub, "/rest/services/F/FeatureServer/1", "https://h"), false, "a repeat's table is not the form's records");
  assert.equal(X.surveyLayerMatches(null, "/x", "https://h"), false);
});

test("the record a selection names, and a mapping written back", () => {
  assert.deepEqual(X.surveySelected({ objectIds: [5, 6], idField: "OBJECTID", label: "ignored" }), { objectId: 5, count: 2, label: "" }, "several are not named by one");
  assert.deepEqual(X.surveySelected({ objectIds: [5], label: " Riverside " }), { objectId: 5, count: 1, label: "Riverside" });
  assert.equal(X.surveySelected({ where: "a = 1" }), null, "a filter selects no record");
  assert.equal(X.surveySelected(null), null);
  const c = X.setSurveyMapping({}, [{ field: "A", question: "a" }, { field: "", question: "b" }]);
  assert.deepEqual(c, { fieldQuestionMapping: [{ field: "A", question: "a" }], activeLinkData: true });
  assert.equal(X.setSurveyMapping(c, []).activeLinkData, false);
  assert.ok(X.FIRST_SET.has("survey123"));
  assert.equal(X.iconOf("survey123"), X.ICON.survey);
  assert.equal(X.kindName("survey123"), "Survey123");
});

// UX review 48 of the Survey123 widget.

test("the frame is told the experience's scheme, as scheme= beside hide=", () => {
  const FORM = "0123456789abcdef0123456789abcdef";
  const o = { formId: FORM, mode: "new", hide: ["navbar", "offline"], mapping: [], linked: false };
  assert.equal(X.surveyUrl(o, null, { scheme: "light" }), `/forms/${FORM}?scheme=light&hide=navbar,offline`);
  assert.equal(X.surveyUrl(o, null, { scheme: "dark" }), `/forms/${FORM}?scheme=dark&hide=navbar,offline`);
  assert.equal(X.surveyUrl(o, null, { scheme: "sepia" }), `/forms/${FORM}?hide=navbar,offline`, "only light or dark");
  assert.equal(X.surveyUrl({ ...o, mode: "edit" }, { objectId: 4 }, { scheme: "light" }), `/forms/${FORM}?mode=edit&objectId=4&scheme=light&hide=navbar,offline`);
  assert.equal(X.surveyUrl({ ...o, mode: "edit" }, null, { scheme: "light" }), null, "no record: still no form");
  assert.ok(X.SURVEY_HIDES.includes("offline"));
});

test("a background colour's scheme, as a browser computes it", () => {
  assert.equal(X.schemeOf("rgb(255, 255, 255)"), "light");
  assert.equal(X.schemeOf("rgb(244, 246, 249)"), "light");
  assert.equal(X.schemeOf("rgb(15, 20, 28)"), "dark");
  assert.equal(X.schemeOf("rgba(23, 29, 39, 0.9)"), "dark");
  assert.equal(X.schemeOf("rgb(21 101 216 / 50%)"), "dark", "a mid blue is dark enough for white text");
  assert.equal(X.schemeOf("color(srgb 0.95 0.96 0.97)"), "light");
  assert.equal(X.schemeOf("color(srgb 0.1 0.1 0.12)"), "dark");
  assert.equal(X.schemeOf("rgba(0, 0, 0, 0)"), null, "transparent: look behind it");
  assert.equal(X.schemeOf("transparent"), null);
  assert.equal(X.schemeOf(""), null);
  assert.equal(X.schemeOf(null), null);
});

test("a mapping offers no system field, and the fields that hold the answer first", () => {
  const info = { objectIdField: "OBJECTID", globalIdField: "GlobalID",
    editFieldsInfo: { creationDateField: "CreationDate", creatorField: "Creator", editDateField: "EditDate", editorField: "Editor" },
    fields: [
      { name: "OBJECTID", type: "esriFieldTypeOID" }, { name: "GlobalID", type: "esriFieldTypeGlobalID" },
      { name: "site", alias: "Site", type: "esriFieldTypeString" }, { name: "trees", type: "esriFieldTypeInteger" },
      { name: "height", type: "esriFieldTypeDouble" }, { name: "seen", type: "esriFieldTypeDate" },
      { name: "created_user", type: "esriFieldTypeString" }, { name: "created_date", type: "esriFieldTypeDate" },
      { name: "last_edited_user", type: "esriFieldTypeString" }, { name: "last_edited_date", type: "esriFieldTypeDate" },
      { name: "CreationDate", type: "esriFieldTypeDate" }, { name: "Editor", type: "esriFieldTypeString" },
      { name: "Shape", type: "esriFieldTypeGeometry" },
    ] };
  const names = type => X.surveyMapFields(info, type).map(f => f.name);
  assert.deepEqual(names(""), ["site", "trees", "height", "seen"], "the layer's order, none of its bookkeeping");
  assert.deepEqual(names("integer"), ["trees", "site", "height", "seen"]);
  assert.deepEqual(names("decimal"), ["trees", "height", "site", "seen"], "each group in the layer's order");
  assert.deepEqual(names("date"), ["seen", "site", "trees", "height"]);
  assert.deepEqual(names("text"), ["site", "trees", "height", "seen"]);
  assert.deepEqual(names("geopoint"), ["site", "trees", "height", "seen"], "a type no field holds: the layer's order");
  assert.equal(X.surveyMapFields(info, "text")[0].alias, "Site");
  assert.deepEqual(X.surveyMapFields(null, "text"), []);
  assert.deepEqual(X.surveyMapFields({ fields: [{ name: "objectid", type: "esriFieldTypeInteger" }, { name: "a", type: "esriFieldTypeString" }] }, "").map(f => f.name), ["a"],
    "objectid by name, whatever its type");
});

test("a table or a list on the layer a Survey123 widget follows lets its rows be picked; a web map's table resolves too", () => {
  const base = sw => X.read({
    dataSources: { ds1: { id: "ds1", type: "WEB_MAP", itemId: "map0001" } },
    pages: { p: { id: "p", layout: { LARGE: "l" } } }, layouts: { l: { type: "FIXED", content: {} } },
    widgets: {
      // No data actions of their own: a widget with them lets its rows be picked anyway (step 49).
      tb: { id: "tb", uri: "widgets/common/table/", enableDataAction: false, config: { layersConfig: [{ useDataSource: { dataSourceId: "ds1-tbl-1", rootDataSourceId: "ds1" }, tableFields: [] }] } },
      li: { id: "li", uri: "widgets/common/list/", enableDataAction: false, useDataSources: [{ dataSourceId: "ds1-tbl-1", rootDataSourceId: "ds1" }], config: {} },
      other: { id: "other", uri: "widgets/common/table/", enableDataAction: false, config: { layersConfig: [{ useDataSource: { dataSourceId: "ds1-op-2", rootDataSourceId: "ds1" }, tableFields: [] }] } },
      ...(sw ? { sv: sw } : {}),
    },
  });
  const use = [{ dataSourceId: "ds1-tbl-1", mainDataSourceId: "ds1-tbl-1", rootDataSourceId: "ds1" }];
  const FORM = "0123456789abcdef0123456789abcdef";
  const picked = sw => Object.fromEntries(X.toDashboard(base(sw)).raw.desktopView.widgets.filter(w => !w.id.startsWith("xbs:")).map(w => [w.id, !!w.selectable]));
  assert.deepEqual(picked({ id: "sv", uri: "widgets/survey123/", useDataSources: use, config: { surveyItemId: FORM, mode: "edit" } }), { tb: true, li: true, other: false });
  assert.deepEqual(picked({ id: "sv", uri: "widgets/survey123/", useDataSources: use, config: { surveyItemId: FORM, mode: "view" } }), { tb: true, li: true, other: false });
  assert.deepEqual(picked({ id: "sv", uri: "widgets/survey123/", useDataSources: use, config: { surveyItemId: FORM, mode: "new", fieldQuestionMapping: [{ field: "a", question: "a" }], activeLinkData: true } }),
    { tb: true, li: true, other: false }, "a new response filled from the selected record");
  assert.deepEqual(picked({ id: "sv", uri: "widgets/survey123/", useDataSources: use, config: { surveyItemId: FORM, mode: "new" } }), { tb: false, li: false, other: false },
    "a new response that reads nothing from the layer");
  assert.deepEqual(picked(null), { tb: false, li: false, other: false });
  assert.deepEqual(X.layerSource(base(null), use[0]), { type: "layerDataSource", itemId: "map0001", layerId: "tbl-1" }, "a table's id is read as a layer's");
});

// ------------------------------------------------------------------------------------- layout widgets (ADR-361 §5.35)

test("a new layout widget holds the layout its kind draws, a sidebar two FIXED panes and a grid two empty halves", () => {
  const raw = { layouts: { layout_0: { type: "FIXED", content: {} } } };
  const row = X.newHeldLayouts(raw, "layout/row");
  assert.equal(raw.layouts[row.DEFAULT.LARGE].type, "ROW");
  const side = X.newHeldLayouts(raw, "layout/sidebar");
  assert.notEqual(side.FIRST.LARGE, side.SECOND.LARGE);
  assert.equal(raw.layouts[side.SECOND.LARGE].type, "FIXED");
  const grid = raw.layouts[X.newHeldLayouts(raw, "layout/grid").DEFAULT.LARGE];
  assert.deepEqual(X.gridLeaves(grid), ["1", "2"]);
  assert.equal(grid.content[1].isPending, true);
  assert.equal(X.newHeldLayouts(raw, "common/text"), null);
});

test("a widget goes into a grid's first empty place, then a new place beside the others, the shares made equal", () => {
  const g = X.blankGrid();
  assert.equal(X.placeIn(g, { type: "WIDGET", widgetId: "w1" }), "1");
  assert.equal(g.content[1].isPending, undefined);
  assert.equal(g.content[1].gridType, 3);
  assert.equal(X.placeIn(g, { type: "WIDGET", widgetId: "w2" }), "2");
  const k = X.placeIn(g, { type: "WIDGET", widgetId: "w3" });
  assert.deepEqual(g.content[0].children, ["1", "2", k]);
  assert.deepEqual(g.content[0].children.map(c => g.content[c].bbox.width), [33.3, 33.3, 33.4]);
  assert.equal(g.content[k].parent, "0");
});

test("a grid whose root is a single place is split to take a second", () => {
  const g = { type: "GRID", content: { 5: { gridType: 3, type: "WIDGET", widgetId: "a", bbox: { width: 100 } } }, setting: { rootItem: "5" } };
  const k = X.placeIn(g, { type: "WIDGET", widgetId: "b" });
  const root = g.content[g.setting.rootItem];
  assert.deepEqual(root.children, ["5", k]);
  assert.equal(g.content[5].parent, g.setting.rootItem);
  assert.deepEqual(X.gridLeaves(g), ["5", k]);
});

test("a flow row, an accordion, a column and a row each place a new widget as Experience Builder writes it", () => {
  const f = { type: "FLEX_ROW", content: {}, order: [] };
  const fk = X.placeIn(f, { type: "WIDGET", widgetId: "a" });
  assert.deepEqual(f.content[fk].bbox, { width: "240px", height: "160px" });
  assert.deepEqual(f.order, [fk]);
  const acc = { type: "ACCORDION", content: {}, order: [] };
  assert.deepEqual(acc.content[X.placeIn(acc, { type: "WIDGET", widgetId: "a" })].setting, { autoProps: { height: "AUTO" } });
  const col = { type: "COLUMN", content: {}, order: [] };
  assert.equal(col.content[X.placeIn(col, { type: "WIDGET", widgetId: "a" })].bbox.height, "300px");
  const row = { type: "ROW", content: { 0: { type: "WIDGET", widgetId: "a", bbox: { left: 0, width: 8 } } }, order: ["0"] };
  const rk = X.placeIn(row, { type: "WIDGET", widgetId: "b" });
  assert.deepEqual([row.content[rk].bbox.left, row.content[rk].bbox.width], [8, 4]);
  const rk2 = X.placeIn(row, { type: "WIDGET", widgetId: "c" });
  assert.deepEqual([row.content[rk2].bbox.left, row.content[rk2].bbox.width], [0, 12]);
});

test("moving in a row lays it out again from the first column, each element keeping its span", () => {
  const row = { type: "ROW", content: { 0: { bbox: { left: 0, width: 8 }, widgetId: "a" }, 1: { bbox: { left: 8, width: 4 }, widgetId: "b" } }, order: ["0", "1"] };
  assert.equal(X.moveIn(row, "1", -1), true);
  assert.deepEqual(row.order, ["1", "0"]);
  assert.deepEqual([row.content[1].bbox.left, row.content[0].bbox.left], [0, 4]);
  assert.equal(X.moveIn(row, "1", -1), false);
  assert.deepEqual(X.placeAmong(row, "0"), { at: 2, of: 2 });
});

test("moving in a grid changes places among the siblings, and the root's split is read and set", () => {
  const g = X.blankGrid();
  X.placeIn(g, { type: "WIDGET", widgetId: "a" });
  X.placeIn(g, { type: "WIDGET", widgetId: "b" });
  assert.equal(X.moveIn(g, "2", -1), true);
  assert.deepEqual(g.content[0].children, ["2", "1"]);
  assert.deepEqual(X.placeAmong(g, "1"), { at: 2, of: 2 });
  assert.equal(X.gridSplit(g), "across");
  X.setGridSplit(g, "tabs");
  assert.equal(X.gridSplit(g), "tabs");
  assert.equal(g.content[0].activeTab, 0);
});

test("a row span is kept inside the twelve columns", () => {
  const one = { type: "ROW", order: ["0"], content: { 0: { type: "WIDGET", widgetId: "a", bbox: { left: 0, width: 12 } } } };
  assert.deepEqual(X.rowSpan(one, "0", 9, 6), { left: 9, width: 3, moved: [] });
  assert.deepEqual(X.rowSpan(one, "0", -2, 0), { left: 0, width: 12, moved: [] });
});

test("a row start never overlaps a neighbour: the later ones move along, the earlier one holds it back", () => {
  const row = { type: "ROW", order: ["0", "1"], content: {
    0: { type: "WIDGET", widgetId: "a", bbox: { left: 0, width: 4 } }, 1: { type: "WIDGET", widgetId: "b", bbox: { left: 4, width: 8 } } } };
  // The first asked to start at the last column: the second goes to a new line.
  const r = X.rowSpan(row, "0", 11, 1);
  assert.deepEqual([r.left, r.width], [11, 1]);
  assert.deepEqual(r.moved, [{ key: "1", left: 0 }]);
  // The second asked to start inside the first: it starts after it.
  X.rowSpan(row, "0", 0, 4);
  const s = X.rowSpan(row, "1", 2, 6);
  assert.deepEqual([s.left, s.width], [4, 6]);
});

test("a query the builder writes asks one clause, with the editor its condition takes, and reads back", () => {
  const use = { dataSourceId: "ds-1", mainDataSourceId: "ds-1", rootDataSourceId: "ds" };
  const q = X.queryItem({ widgetId: "widget_3", configId: "17", name: "By owner", use, fieldName: "OWNER", kind: "STRING", condition: "CONTAINS", label: "Owner", hint: "Part of a name", titleField: "ADDRESS" });
  assert.equal(q.outputDataSourceId, "widget_3_output_17");
  assert.equal(q.sqlExprObj.sql, "");
  assert.equal(q.sqlExprObj.displaySQL, "(OWNER contains ?)");
  assert.equal(q.sqlExprObj.parts[0].valueOptions.inputEditor, "TEXT_BOX");
  assert.equal(q.resultTitleExpression, "{ADDRESS}");
  const read = X.queryItems({ config: { queryItems: [q] } })[0];
  assert.equal(read.asks[0].field, "OWNER");
  assert.equal(read.asks[0].operator, "STRING_OPERATOR_CONTAINS");
  assert.equal(read.label, "Owner");
  assert.deepEqual(X.queryAsk(q), { field: "OWNER", kind: "STRING", condition: "CONTAINS", list: false, label: "Owner", hint: "Part of a name" });
  const list = X.queryItem({ widgetId: "w", configId: "1", fieldName: "ZONE", kind: "STRING", condition: "IS", list: true });
  assert.equal(list.sqlExprObj.parts[0].valueOptions.inputEditor, "SIMPLE_SELECT");
  assert.equal(list.sqlExprObj.parts[0].valueOptions.sourceType, "UNIQUE");
  assert.equal(X.queryItem({ widgetId: "w", configId: "1", fieldName: "D", kind: "DATE", condition: "IS_BETWEEN" }).sqlExprObj.parts[0].valueOptions.inputEditor, "DOUBLE_DATE_PICKER");
  // One day asks with a date picker, as 43 of the survey's 49 IS_ON clauses do, never a text box (format §5.14).
  assert.equal(X.queryItem({ widgetId: "w", configId: "1", fieldName: "D", kind: "DATE", condition: "IS_ON", list: true }).sqlExprObj.parts[0].valueOptions.inputEditor, "DATE_PICKER");
  assert.throws(() => X.queryItem({ widgetId: "w", configId: "1", fieldName: "X; drop", kind: "STRING", condition: "IS" }));
  assert.throws(() => X.queryItem({ widgetId: "w", configId: "1", fieldName: "N", kind: "NUMBER", condition: "CONTAINS" }));
});

test("an experience's languages, its translation keys, and a translated copy (format §5.26)", () => {
  const raw = { mainLocale: "en", translations: [{ value: "es", label: "Español / Spanish" }, { value: "../x" }, { value: "es" }],
    widgets: { widget_1: { label: "Title", config: { text: "<p>Hello</p>", list: [{ label: "a" }] } } }, pages: { page_1: { label: "Home" } } };
  const l = X.languagesOf(raw);
  assert.equal(l.main, "en");
  assert.deepEqual(l.list.map(x => x.value), ["en", "es"]);
  assert.deepEqual(X.translationPath("widgets.widget_71.config.d['widget_23-dataSource_1'].c[0].label"),
    ["widgets", "widget_71", "config", "d", "widget_23-dataSource_1", "c", 0, "label"]);
  for (const bad of ["", "a..b", "a.", ".a", "a[x]", "__proto__.polluted", "a.constructor.prototype"]) assert.equal(X.translationPath(bad), null, bad);
  const done = X.translated(raw, { "widgets.widget_1.label": "Título", "widgets.widget_1.config.text": "", "widgets.widget_1.config.list[0].label": "b",
    "widgets.widget_1.config.missing": "x", "widgets.widget_1.config": "not a string there", "__proto__.polluted": "yes" });
  assert.equal(done.count, 2);
  assert.equal(done.raw.widgets.widget_1.label, "Título");
  assert.equal(done.raw.widgets.widget_1.config.text, "<p>Hello</p>");
  assert.equal(done.raw.widgets.widget_1.config.list[0].label, "b");
  assert.equal(raw.widgets.widget_1.label, "Title");
  assert.equal({}.polluted, undefined);
  assert.equal(X.readerLocale(raw, "es", null), "es");
  assert.equal(X.readerLocale(raw, "fr", "es"), "es");
  assert.equal(X.readerLocale(raw, "fr", null), "en");
  assert.deepEqual(X.translatableTexts(raw).map(x => x.key), ["widgets.widget_1.label", "widgets.widget_1.config.text", "pages.page_1.label"]);
});

test("Login, Language Switcher and Theme Mode Switcher are drawn, with icons and names", () => {
  for (const k of ["common/login", "common/language-switcher", "common/theme-mode"]) {
    assert.ok(X.FIRST_SET.has(k), k);
    assert.notEqual(X.iconOf(k), X.iconOf("common/unknown-kind"));
  }
  assert.equal(X.kindName("common/theme-mode"), "Theme mode switcher");
  assert.equal(X.kindName("common/language-switcher"), "Language switcher");
});

test("a timeline's time: its settings, its span, its steps and the SQL of a step (format §5.28)", () => {
  const own = X.timelineOptions({ config: { dataSourceType: "FEATURE_LAYER", applyFilteringByDefault: false, displayAccuracy: "day",
    timeSettings: { startTime: { value: "MIN" }, endTime: { value: "MAX" }, timeDisplayStrategy: "CUMULATIVE", stepLength: { val: 10, unit: "day" }, speed: "FAST" } } });
  assert.deepEqual([own.source, own.filter, own.strategy, own.speed, own.accuracy], ["FEATURE_LAYER", false, "CUMULATIVE", 1000, "day"]);
  const ext = [Date.UTC(2026, 0, 1), Date.UTC(2026, 1, 1)];
  const stops = X.timeStops(X.timeBound(own.start, ext), X.timeBound(own.end, ext), own);
  assert.deepEqual(stops.map(x => new Date(x).toISOString().slice(0, 10)), ["2026-01-01", "2026-01-11", "2026-01-21", "2026-01-31", "2026-02-01"]);
  assert.deepEqual(X.timeWindow(stops, 2, "CUMULATIVE"), [stops[0], stops[3]]);
  assert.deepEqual(X.timeWindow(stops, 2, "CURRENT"), [stops[2], stops[3]]);
  assert.deepEqual(X.timeWindow(stops, 99, "CURRENT"), [stops[3], stops[4]]);
  assert.equal(X.timeWhere({ startTimeField: "t" }, stops[0], stops[1], false), "t >= TIMESTAMP '2026-01-01 00:00:00' AND t < TIMESTAMP '2026-01-11 00:00:00'");
  assert.equal(X.timeWhere({ startTimeField: "s", endTimeField: "e" }, stops[0], stops[1]), "s <= TIMESTAMP '2026-01-11 00:00:00' AND (e >= TIMESTAMP '2026-01-01 00:00:00' OR e IS NULL)");
  assert.equal(X.timeWhere({}, 1, 2), "");
  assert.throws(() => X.timeWhere({ startTimeField: "t; drop" }, 1, 2));
  // TODAY is the start of this day, moved by its offset; a month is the calendar's.
  const now = Date.UTC(2026, 11, 21, 15, 30);
  assert.equal(X.timeBound({ value: "TODAY", offset: { val: -1, unit: "day" } }, null, now), Date.UTC(2026, 11, 20));
  assert.equal(X.timeBound({ value: "NOW" }, null, now), now);
  assert.equal(X.timeAdd(Date.UTC(2026, 0, 15), 1, "month"), Date.UTC(2026, 1, 15));
  assert.equal(X.timeAdd(0, 2, "esriTimeUnitsHours"), 72e5);
  // The web map's time slider, when the widget honours it.
  const wm = X.timelineOptions({ config: { honorTimeSettings: true, timeSettings: { stepLength: { val: 5, unit: "day" } } } },
    { widgets: { timeSlider: { properties: { startTime: 10, endTime: 20, thumbCount: 1, thumbMovingRate: 2000, timeStopInterval: { interval: 1, units: "esriTimeUnitsHours" } } } } });
  assert.deepEqual([wm.start.value, wm.end.value, wm.step.unit, wm.strategy, wm.speed], [10, 20, "hour", "INSTANT", 2000]);
  assert.equal(X.timelineOptions({ config: {} }).count, 10);
  assert.deepEqual(X.timeExtentOf([{ timeExtent: [5, 9] }, { timeExtent: [1, 7] }, {}]), [1, 9]);
  assert.equal(X.timeStops(1000, 1000, own).length, 1);
  assert.ok(X.timeStops(0, 1e15, { step: { val: 1, unit: "second" } }).length <= 1002);
});

test("a date filter's days, its layers by either route, and the SQL of a day or a range (format §5.29)", () => {
  const now = new Date(2026, 11, 21, 15).getTime();
  assert.deepEqual(X.dateFilterOptions({ config: { selectionMode: "SINGLE", defaultDay: "TODAY" } }, now), { range: false, inline: false, auto: true, from: "2026-12-21", to: "" });
  assert.deepEqual(X.dateFilterOptions({ config: { selectionMode: "RANGE", filterStyle: "INLINE", autoApply: false, defaultDay: ["2024-01-01", "TODAY"] } }, now),
    { range: true, inline: true, auto: false, from: "2024-01-01", to: "2026-12-21" });
  assert.deepEqual(X.dateFilterOptions({ config: { selectionMode: "RANGE", defaultDay: ["", ""] } }, now).from, "");
  assert.equal(X.dateFilterOptions({ config: { defaultDay: "not a day" } }, now).from, "");
  const use = id => ({ dataSourceId: id, mainDataSourceId: id, rootDataSourceId: "dataSource_1" });
  const own = X.dateFilterLayers({ config: { addSourceByData: true, layerConfigList: [{ useDataSource: use("dataSource_1-0"), startField: "Fecha", endField: null }, { useDataSource: use("dataSource_1-1") }] } });
  assert.deepEqual(own.map(l => [l.ds, l.start, l.end]), [["dataSource_1-0", "Fecha", null]]);
  const maps = X.dateFilterLayers({ config: { addSourceByData: false, mapViewConfigList: { "widget_1-dataSource_1": { layerConfigList: [{ useDataSource: use("dataSource_1-a"), startField: "s", endField: "e" }] } } } });
  assert.deepEqual(maps.map(l => [l.ds, l.start, l.end]), [["dataSource_1-a", "s", "e"]]);
  assert.equal(X.dateWhere({ start: "t" }, "2025-08-13"), "t >= TIMESTAMP '2025-08-13 00:00:00' AND t < TIMESTAMP '2025-08-14 00:00:00'");
  assert.equal(X.dateWhere({ start: "t" }, "2025-08-13", "2025-08-15"), "t >= TIMESTAMP '2025-08-13 00:00:00' AND t < TIMESTAMP '2025-08-16 00:00:00'");
  assert.equal(X.dateWhere({ start: "t" }, "", "2025-08-15"), "t < TIMESTAMP '2025-08-16 00:00:00'");
  assert.equal(X.dateWhere({ start: "t" }, "2025-08-13", ""), "t >= TIMESTAMP '2025-08-13 00:00:00'");
  assert.equal(X.dateWhere({ start: "s", end: "e" }, "2025-08-13"), "s < TIMESTAMP '2025-08-14 00:00:00' AND (e >= TIMESTAMP '2025-08-13 00:00:00' OR e IS NULL)");
  assert.equal(X.dateWhere({ start: "t" }, "", ""), "");
  assert.equal(X.dateWhere({ start: "t" }, ""), "");
  assert.throws(() => X.dateWhere({ start: "t or 1=1" }, "2025-08-13"));
});

test("a date filter's layers are sources filtering the map layer and the widgets reading them", () => {
  const raw = { dataSources: { dataSource_1: { id: "dataSource_1", type: "WEB_MAP", itemId: "wm1" } },
    widgets: {
      widget_1: { id: "widget_1", uri: "widgets/arcgis/arcgis-map/", useDataSources: [{ dataSourceId: "dataSource_1" }], config: { initialMapDataSourceID: "dataSource_1" } },
      widget_2: { id: "widget_2", uri: "widgets/common/date-filter/", config: { addSourceByData: true, selectionMode: "SINGLE", autoApply: true,
        layerConfigList: [{ useDataSource: { dataSourceId: "dataSource_1-obs", mainDataSourceId: "dataSource_1-obs", rootDataSourceId: "dataSource_1" }, startField: "observed", endField: null }] } } },
    pages: { page_1: { id: "page_1", layout: {} } }, layouts: {} };
  const d = X.toDashboard(X.read(raw));
  const f = d.raw.desktopView.widgets.find(w => w.id === "xbd:widget_2:dataSource_1-obs");
  assert.ok(f && f.type === "xbFilter");
  assert.deepEqual(f.events[0].actions[0].targets, [{ targetId: "widget_1#obs", by: "whereClause" }]);
});

test("a span is written in the language's own range, one date when both ends fall on it", () => {
  const a = Date.UTC(2025, 7, 12, 12), b = Date.UTC(2025, 7, 13, 11, 59);
  assert.ok(!/ to /.test(X.timeRangeText(a, b, "day", "tr")));
  assert.equal(X.timeRangeText(Date.UTC(2025, 7, 12), Date.UTC(2025, 7, 12, 23), "day", "en"), X.timeText(Date.UTC(2025, 7, 12), "day", "en"));
  assert.match(X.timeRangeText(a, b, "day", "en"), /12.+13/);
});

test("a time put back to the start of its unit, in UTC", () => {
  const t0 = Date.UTC(2025, 7, 13, 12, 34, 56); // a Wednesday
  assert.equal(X.timeFloor(t0, "day"), Date.UTC(2025, 7, 13));
  assert.equal(X.timeFloor(t0, "esriTimeUnitsMonths"), Date.UTC(2025, 7, 1));
  assert.equal(X.timeFloor(t0, "year"), Date.UTC(2025, 0, 1));
  assert.equal(X.timeFloor(t0, "week"), Date.UTC(2025, 7, 11));
  assert.equal(X.timeFloor(t0, "hour"), Date.UTC(2025, 7, 13, 12));
  assert.equal(X.timeFloor(t0, "second"), t0);
});

// ---- Analysis (format §5.32)

test("an Analysis's tools: the name shown, the inputs asked, the outputs, and whether this page can reach each", () => {
  const info = { name: "Halo", displayName: "Halo", executionType: "esriExecutionTypeSynchronous", parameters: [
    { name: "in_features", dataType: "GPFeatureRecordSetLayer", direction: "esriGPParameterDirectionInput", parameterType: "esriGPParameterTypeRequired" },
    { name: "how_far", dataType: "GPLinearUnit", direction: "esriGPParameterDirectionInput", parameterType: "esriGPParameterTypeOptional", defaultValue: { distance: 5, units: "esriKilometers" } },
    { name: "kind", displayName: "Kind", dataType: "GPString", choiceList: ["a", "b"], defaultValue: "b", direction: "esriGPParameterDirectionInput" },
    { name: "out_layer", displayName: "Out", dataType: "GPFeatureRecordSetLayer", direction: "esriGPParameterDirectionOutput" },
  ] };
  const w = { config: { toolList: [
    { id: "1", type: "custom", toolName: "Halo", config: { toolInfo: info, toolUrl: "https://here.example/rest/services/Tools/t/GPServer/Halo",
      option: { toolDisplayName: "Ring" }, output: { addResultLayersToMapAuto: { out_layer: false } } } },
    { id: "2", type: "custom", toolName: "Far", config: { toolInfo: { name: "Far" }, toolUrl: "https://elsewhere.example/GPServer/Far" } },
  ] } };
  const [ring, far] = X.analysisTools(w, "https://here.example");
  assert.equal(ring.label, "Ring");
  assert.equal(ring.here, true);
  assert.equal(ring.sync, true);
  assert.deepEqual(ring.inputs.map(i => [i.name, i.kind, i.required]), [["in_features", "layer", true], ["how_far", "distance", false], ["kind", "choice", true]]);
  assert.deepEqual(ring.inputs[1].start, { distance: 5, units: "esriKilometers" });
  assert.equal(ring.inputs[1].label, "How far");
  assert.equal(ring.inputs[2].start, "b");
  assert.deepEqual(ring.outputs.map(o => [o.name, o.toMap]), [["out_layer", false]]);
  assert.equal(far.here, false);
});

test("what a field sends for its parameter, or why it cannot", () => {
  assert.deepEqual(X.gpValue({ kind: "text", required: true }, ""), { error: "required" });
  assert.deepEqual(X.gpValue({ kind: "text", required: false }, " "), { value: "" });
  assert.deepEqual(X.gpValue({ kind: "integer", required: false }, "2.5"), { error: "integer" });
  assert.deepEqual(X.gpValue({ kind: "number", required: true }, "2,5"), { value: "2.5" });
  assert.deepEqual(X.gpValue({ kind: "distance", required: true }, { distance: "3", units: "esriMiles" }), { value: '{"distance":3,"units":"esriMiles"}' });
  assert.deepEqual(X.gpValue({ kind: "layer", required: true }, "https://h/x/FeatureServer/0"), { value: '{"url":"https://h/x/FeatureServer/0"}' });
  assert.deepEqual(X.gpValue({ kind: "address", required: true }, "http://h/f.zip"), { error: "address" });
  assert.deepEqual(X.gpValue({ kind: "multi", required: false }, ["a", "b"]), { value: '["a","b"]' });
  assert.deepEqual(X.gpValue({ kind: "boolean", required: false }, false), { value: "false" });
  assert.deepEqual(X.gpValue({ kind: "date", required: true }, "2026-12-21"), { value: String(Date.UTC(2026, 11, 21)) });
});

test("a tool added from this server is kept as Experience Builder keeps one", () => {
  const e = X.analysisEntry("https://h/rest/services/Tools/t/GPServer/Count", { name: "Count", displayName: "Count features", parameters: [] }, "id-1");
  assert.equal(e.type, "custom");
  assert.equal(e.analysisEngine, "standard");
  assert.equal(e.toolName, "Count");
  assert.equal(e.config.toolUrl, "https://h/rest/services/Tools/t/GPServer/Count");
  assert.equal(e.config.option.toolDisplayName, "Count features");
});

test("a date filter's calendar: the week's first day by language, six weeks a month, and months moved (ADR-361 §5.35)", () => {
  assert.equal(X.weekStart("tr"), 1);
  assert.equal(X.weekStart("en-US"), 0);
  assert.equal(X.weekStart("ar"), 6);
  const dec = X.calendarWeeks(2026, 11, 1);
  assert.equal(dec.length, 6);
  assert.ok(dec.every(w => w.length === 7));
  assert.deepEqual(dec[0][0], { iso: "2026-11-30", day: 30, inMonth: false });
  assert.deepEqual(dec[0][1], { iso: "2026-12-01", day: 1, inMonth: true });
  assert.equal(dec.flat().filter(d => d.inMonth).length, 31);
  assert.equal(X.calendarWeeks(2026, 11, 0)[0][2].iso, "2026-12-01");
  assert.equal(X.calendarWeeks(2026, 1, 6)[0][0].iso, "2026-01-31");
  assert.equal(X.addMonths("2026-01-31", 1), "2026-02-28");
  assert.equal(X.addMonths("2024-03-31", -1), "2024-02-29");
  assert.equal(X.addMonths("2026-12-15", 1), "2027-01-15");
  assert.equal(X.addMonths("2026-05-10", -12), "2025-05-10");
});

test("a feature report's choices, the templates it offers, and a record's line (format §5.30)", () => {
  const w = { config: { surveyItemId: " 12cc43aa879844a68d189597e05c4c22 ", reportTemplateIds: ["9dac43640a4342ac8b0c9da298ce79d2"], reportName: "${codigo}",
    inputFeatureTemplate: "Código: {codigo}", hides: ["saveToAGSAccount", "selectTemplate"], generateReportLabel: "Generar informe" },
    useDataSources: [{ dataSourceId: "dataSource_1-x-selection", mainDataSourceId: "dataSource_1-x", rootDataSourceId: "dataSource_1", dataViewId: "selection" }] };
  const o = X.reportOptions(w);
  assert.equal(o.formId, "12cc43aa879844a68d189597e05c4c22");
  assert.equal(o.name, "${codigo}");
  assert.deepEqual(o.hide, ["saveToAGSAccount", "selectTemplate"]);
  assert.equal(o.labels.make, "Generar informe");
  assert.equal(o.use.mainDataSourceId, "dataSource_1-x");
  assert.equal(X.reportOptions({ config: {} }).use, null);
  assert.deepEqual(X.reportTemplatesOffered(["9dac43640a4342ac8b0c9da298ce79d2"], ["a.docx", "b.docx"]), ["a.docx", "b.docx"]);
  assert.deepEqual(X.reportTemplatesOffered(["B.DOCX"], ["a.docx", "b.docx"]), ["b.docx"]);
  assert.deepEqual(X.reportTemplatesOffered([], []), []);
  assert.equal(X.reportLine("Código: {CODIGO}  {missing}", { codigo: "R-12" }), "Código: R-12");
  assert.equal(X.reportLine("", { a: 1 }), "");
  assert.ok(X.FIRST_SET.has("common/feature-report"));
});

test("an experience's map: its pop-ups as `disablePopUp` says, and a click selects on its layers with the map's own actions (§5.35 step 6)", () => {
  const m = X.read({
    pages: { p: { id: "p", layout: { LARGE: "l" } } },
    dataSources: { ds1: { id: "ds1", type: "WEB_MAP", itemId: "map0001" }, ds2: { id: "ds2", type: "WEB_MAP", itemId: "map0002" } },
    widgets: {
      m: { id: "m", uri: "widgets/arcgis/arcgis-map/", config: { disablePopUp: true, selectionHighlightColor: "#fbad51" }, useDataSources: [{ dataSourceId: "ds1" }] },
      m2: { id: "m2", uri: "widgets/arcgis/arcgis-map/", config: { showPopupUponSelection: true, selectionHighlightColor: "rgba(0,255,255,0)" }, useDataSources: [{ dataSourceId: "ds2" }] },
      fi: { id: "fi", uri: "widgets/arcgis/feature-info/", config: { styleType: "usePopupDefined" }, useDataSources: [{ dataSourceId: "ds1-op-7", rootDataSourceId: "ds1" }] },
      fc: { id: "fc", uri: "widgets/arcgis/feature-info/", config: { styleType: "custom", media: false, lastEditInfo: false, limitGraphics: true, maxGraphics: 1 }, useDataSources: [{ dataSourceId: "ds2-op-1", rootDataSourceId: "ds2" }] },
      tb: { id: "tb", uri: "widgets/common/table/", config: { layersConfig: [{ useDataSource: { dataSourceId: "ds2-op-1", rootDataSourceId: "ds2" }, tableFields: [] }] } },
    },
    messageConfigs: {
      mc1: { id: "mc1", widgetId: "m", messageType: "DATA_RECORDS_SELECTION_CHANGE", actions: [
        { widgetId: "m2", actionName: "zoomToFeature" }, { widgetId: "x", actionName: "openSidebar" }, { actionName: "select data record action" }] },
    },
  });
  assert.deepEqual(X.mapClickActions(m, "m"), [{ action: "zoom", target: "m2", layer: null }]);
  const byId = Object.fromEntries(X.toDashboard(m).raw.desktopView.widgets.map(w => [w.id, w]));
  assert.equal(byId.m.showPopup, false);
  assert.equal(byId.m2.showPopup, true);
  assert.deepEqual(byId.m.selectLayers.events, [{ type: "selectionChanged", actions: [{ type: "zoom", targets: [{ targetId: "m2", by: "whereClause" }] }] }]);
  assert.deepEqual(byId.m.selectLayers.follow, { "op-7": ["fi"] });
  assert.equal(byId.m.selectLayers.colour, "rgb(251,173,81)");
  assert.equal(byId.m2.selectLayers.colour, undefined);
  assert.equal(byId.fi.usePopup, true);
  // `styleType` is the text's style (INFERRED (dddddddd)): a custom one still shows the pop-up, in its own colours.
  assert.equal(byId.fc.usePopup, true);
  assert.equal(byId.fc.textStyle, undefined);
  assert.deepEqual(byId.fc.parts, { fields: true, media: false, attachments: true });
  assert.equal(byId.fc.lastEdit, false);
  assert.equal(byId.fc.maxRecords, 1);
  assert.equal(byId.fi.lastEdit, true);
  // showPopupUponSelection: a row picked in a table of one of the map's layers opens its pop-up.
  assert.deepEqual(byId.tb.events[0].actions.find(a => a.type === "identify"), { type: "identify", targets: [{ targetId: "m2", by: "whereClause" }] });
});

test("a map's EXTENT_CHANGE keeps other maps on its place and filters widgets to its area (§5.35 step 7)", () => {
  const m = X.read({
    pages: { p: { id: "p", layout: { LARGE: "l" } } },
    dataSources: { ds1: { id: "ds1", type: "WEB_MAP", itemId: "map0001" } },
    widgets: {
      a: { id: "a", uri: "widgets/arcgis/arcgis-map/", config: {}, useDataSources: [{ dataSourceId: "ds1" }] },
      b: { id: "b", uri: "widgets/arcgis/arcgis-map/", config: {}, useDataSources: [{ dataSourceId: "ds1" }] },
      tb: { id: "tb", uri: "widgets/common/table/", config: { layersConfig: [{ useDataSource: { dataSourceId: "ds1-op-7", rootDataSourceId: "ds1" }, tableFields: [] }] } },
    },
    messageConfigs: {
      e1: { id: "e1", widgetId: "a", messageType: "EXTENT_CHANGE", actions: [
        { widgetId: "b", actionName: "zoomToFeature" }, { widgetId: "a", actionName: "panTo" },
        { actionName: "filter data record action", config: [
          { actionUseDataSource: { dataSourceId: "ds1-op-7", rootDataSourceId: "ds1" }, enableQueryWithCurrentExtent: true },
          { actionUseDataSource: { dataSourceId: "ds1-op-7", rootDataSourceId: "ds1" }, enableQueryWithCurrentExtent: false }] }] },
    },
  });
  const events = X.mapExtentEvents(m, "a");
  assert.deepEqual(events[0].actions[0], { type: "setExtent", targets: [{ targetId: "b" }] });
  // The table and map b's layer read the data source; map a's own layer is not filtered by its own area.
  assert.deepEqual(events[0].actions[1].targets.map(t => t.targetId).sort(), ["b#op-7", "tb#main"]);
  const byId = Object.fromEntries(X.toDashboard(m).raw.desktopView.widgets.map(w => [w.id, w]));
  assert.equal(byId.a.events.at(-1).type, "extentChanged");
  assert.equal(byId.b.events, undefined);
});

test("a Select widget offers its own tools in Portal's order, and selects in the layers its map info names", () => {
  const model = { dataSources: { ds: { id: "ds", type: "WEB_MAP", itemId: "wm" } } };
  assert.deepEqual(X.selectOptions(model, { config: {} }), { tools: ["rectangle"], partly: true, layers: null });
  const w = {
    config: {
      interactiveTools: { tools: ["point", "rectangle", "lasso"], partiallyWithin: false },
      mapInfo: { ds: { dataSourceItems: [{ useDataSource: { dataSourceId: "ds-roads", mainDataSourceId: "ds-roads", rootDataSourceId: "ds" } }] } },
    },
  };
  assert.deepEqual(X.selectOptions(model, w), { tools: ["rectangle", "point"], partly: false, layers: ["roads"] });
  w.config.mapInfo.ds.syncWithMap = true;
  assert.equal(X.selectOptions(model, w).layers, null);
});

test("a Select widget's selection by another layer's shapes: its sources, its relationships in Portal's order, and its distance", () => {
  const model = { dataSources: { ds: { id: "ds", type: "WEB_MAP", itemId: "wm" } } };
  assert.equal(X.selectSpatial(model, { config: {} }), null);
  assert.equal(X.selectSpatial(model, { config: { spatialSelection: { enable: false } } }), null);
  const w = { config: { spatialSelection: { enable: true,
    useDataSources: [{ dataSourceId: "ds-parcels-selection", mainDataSourceId: "ds-parcels", rootDataSourceId: "ds", dataViewId: "selection" }],
    relationships: ["Within", "Intersects", "Contains", "Nonsense"], buffer: { enable: true, distance: 50, unit: "Yards" } } } };
  const sp = X.selectSpatial(model, w);
  assert.deepEqual(sp.sources, ["parcels"]);
  // Contains selects the features that contain the shapes, which the query asks as the shapes being within them.
  assert.deepEqual(sp.rels, [{ key: "Intersects", rel: "esriSpatialRelIntersects" }, { key: "Contains", rel: "esriSpatialRelWithin" },
    { key: "Within", rel: "esriSpatialRelContains" }]);
  assert.deepEqual(sp.buffer, { distance: 50, unit: "Yards", units: "esriSRUnit_Foot", factor: 3 });
  const bare = X.selectSpatial(model, { config: { spatialSelection: { enable: true, buffer: { enable: false, distance: 5 } } } });
  assert.deepEqual(bare, { sources: [], rels: [{ key: "Intersects", rel: "esriSpatialRelIntersects" }], buffer: null });
});

test("an Edit draws the web map's form: its fields under their labels, its text, and a group that keeps a field", () => {
  const fields = [{ name: "reading", alias: "reading" }, { name: "station", alias: "station" }];
  const form = { formElements: [
    { type: "text", text: "Fill in **this**.", textFormat: "markdown" },
    { type: "field", fieldName: "READING", label: "Reading value", description: "Whole numbers" },
    { type: "field", fieldName: "objectid" },
    { type: "group", label: "More", initialState: "collapsed", formElements: [{ type: "field", fieldName: "station" }, { type: "attachment" }] },
    { type: "group", label: "Empty", formElements: [{ type: "field", fieldName: "globalid" }] },
    { type: "relationship" },
  ] };
  const out = X.editFormLayout(form, fields);
  assert.deepEqual(out.map(x => [x.type, x.key]), [["text", "0"], ["field", "1"], ["group", "3"]]);
  assert.equal(out[0].markdown, true);
  assert.equal(out[1].field.alias, "Reading value");
  assert.equal(out[1].hint, "Whole numbers");
  assert.equal(out[2].collapsed, true);
  assert.deepEqual(out[2].children.map(c => [c.key, c.field.alias]), [["3.0", "station"]]);
  assert.deepEqual(X.editFormLayout({ formElements: [{ type: "text", text: "Only words" }] }, fields), []);
  assert.deepEqual(X.editFormLayout(null, fields), []);
  const o = X.editOptions({ config: { layersConfig: [{ useDataSource: {}, layerHonorMode: "CUSTOM" }, { useDataSource: {} }] } });
  assert.deepEqual(o.layers.map(l => l.honor), ["custom", "webmap"]);
});

test("a query's order, its spatial filter and its messages are read as Portal writes them", () => {
  assert.deepEqual(X.querySort([{ jimuFieldName: "reading", order: "DESC" }, { jimuFieldName: "bad name" }, { jimuFieldName: "station" }]),
    [{ field: "reading", order: "DESC" }, { field: "station", order: "ASC" }]);
  assert.equal(X.querySpatial({ useSpatialFilter: false, spatialFilterTypes: ["CurrentMapExtent"] }), null);
  assert.equal(X.querySpatial({ useSpatialFilter: true, spatialFilterTypes: [] }), null);
  assert.deepEqual(X.querySpatial({ useSpatialFilter: true, spatialFilterTypes: ["InteractiveDrawMode"], spatialInteractiveCreateToolTypes: ["Circle", "Point", "Lasso"],
    spatialInteractiveEnableBuffer: true, spatialInteractiveBufferDistance: 2, spatialInteractiveBufferUnit: "Miles", spatialRelations: ["within"], spatialMapWidgetIds: ["widget_2"] }),
  { extent: false, shapes: ["Point", "Circle"], within: true, relation: null, buffer: { distance: 2, unit: "Miles" }, maps: ["widget_2"] });
  const all = X.querySpatial({ useSpatialFilter: true, spatialFilterTypes: ["CurrentMapExtent", "InteractiveDrawMode"], spatialInteractiveBufferUnit: "Parsecs" });
  assert.deepEqual([all.extent, all.shapes, all.buffer, all.within], [true, X.QUERY_SHAPES, null, false]);
  assert.deepEqual(X.bufferParams(10, "Yards"), { distance: 9.144, units: "esriSRUnit_Meter" });
  assert.deepEqual(X.bufferParams(1, "Miles"), { distance: 1, units: "esriSRUnit_StatuteMile" });
  const model = { widgets: { q: { uri: "widgets/arcgis/query/" }, m: { uri: "widgets/arcgis/arcgis-map/" }, t: { uri: "widgets/common/table/" } }, messageConfigs: {
    a: { widgetId: "q", messageType: "DATA_RECORD_SET_CHANGE", actions: [{ widgetId: "m", actionName: "zoomToFeature" }, { widgetId: "t", actionName: "filter" }] },
    b: { widgetId: "q", messageType: "DATA_RECORDS_SELECTION_CHANGE", actions: [{ widgetId: "m", actionName: "panTo" }, { widgetId: "m", actionName: "flash" }] } } };
  assert.deepEqual(X.queryMessages(model, "q"), { set: { zoom: true, pan: false, flash: false, show: false }, pick: { zoom: false, pan: true, flash: true, show: false } });
  assert.deepEqual(X.queryMessages(model, "other"), { set: null, pick: null });
});

test("a filter's clauses: what it asks, a group on several layers, days relative to the reader's today (§5.35 step 11)", () => {
  const a = { dataSourceId: "ds-a", mainDataSourceId: "ds-a", rootDataSourceId: "ds" };
  const b = { dataSourceId: "ds-b", mainDataSourceId: "ds-b", rootDataSourceId: "ds" };
  const ask = (field, operator, editor, label) => ({ type: "SINGLE", jimuFieldName: field, operator, displayType: "USE_ASK_FOR_VALUE",
    valueOptions: { sourceType: "USER_INPUT", inputEditor: editor, value: null }, askForValueOptions: { label, hint: "" }, caseSensitive: false });
  const fixed = (field, operator, value) => ({ type: "SINGLE", jimuFieldName: field, operator, displayType: "NONE", valueOptions: { sourceType: "USER_INPUT", value } });
  const w = { id: "f", uri: "widgets/common/filter/", config: { logicalOperator: "AND", filterItems: [
    // Asks for a kind and a size range, inside a set; its stored SQL is empty, as in 9,019 of the survey's filters.
    { name: "Find", useDataSources: [a], sqlExprObj: { logicalOperator: "AND", parts: [ask("kind", "STRING_OPERATOR_IS", "TEXT_BOX", "Kind"),
      { type: "SET", logicalOperator: "OR", parts: [ask("area", "NUMBER_OPERATOR_IS_BETWEEN", "DOUBLE_NUMBER_SELECTOR", "Area")] }], sql: "" } },
    // A relative day: its stored SQL was frozen on the day it was saved and is not used.
    { name: "Recent", useDataSources: [a], sqlExprObj: { logicalOperator: "OR", parts: [fixed("seen", "DATE_OPERATOR_IS_IN_THE_LAST", [{ value: 7, label: "DAY" }]),
      fixed("seen", "DATE_OPERATOR_IS_ON", [{ value: "TODAY", label: "Today" }])], sql: "seen > TIMESTAMP '2000-01-01 00:00:00'" } },
    // One clause on two layers, a different field on each.
    { type: "GROUP", name: "Big", useDataSources: [a, b], sqlExprObjForGroup: [
      { dataSourceId: "ds-a", fieldList: ["area"], clause: fixed("area", "NUMBER_OPERATOR_IS_AT_LEAST", [{ value: 10, label: "10" }]) },
      { dataSourceId: "ds-b", fieldList: ["size_m2"] }] },
    // An operator Studio does not read keeps the stored SQL.
    { name: "Odd", useDataSources: [b], sqlExprObj: { parts: [fixed("t", "TIME_ONLY_OPERATOR_IS_BEFORE", [{ value: "17:00" }])], sql: "t < '17:00'" } },
  ] } };
  const items = X.filterItems(w);
  assert.deepEqual(items[0].asks.map(x => [x.key, x.field, x.operator, x.label]),
    [["a0", "kind", "STRING_OPERATOR_IS", "Kind"], ["a1", "area", "NUMBER_OPERATOR_IS_BETWEEN", "Area"]]);
  assert.deepEqual(items[2].uses.map(u => u.dataSourceId), ["ds-a", "ds-b"]);
  const now = new Date(2026, 11, 22, 9, 30, 0);
  assert.equal(X.filterItemSql(items[0], "ds-a", {}, now), "", "an asking filter not answered filters nothing");
  assert.equal(X.filterItemSql(items[0], "ds-a", { a0: "Oak" }, now), "UPPER(kind) = 'OAK'");
  assert.equal(X.filterItemSql(items[0], "ds-a", { a0: "Oak", a1: { from: "2", to: "" } }, now), "(UPPER(kind) = 'OAK') AND (area >= 2)");
  const recent = X.filterItemSql(items[1], "ds-a", {}, now);
  assert.match(recent, /^\(seen BETWEEN TIMESTAMP '2026-12-1[45] \d\d:30:00' AND TIMESTAMP '2026-12-2[12] \d\d:30:00'\) OR \(seen BETWEEN TIMESTAMP '2026-12-22 00:00:00' AND TIMESTAMP '2026-12-22 23:59:59'\)$/);
  assert.equal(X.filterItemSql(items[2], "ds-a", {}, now), "area >= 10");
  assert.equal(X.filterItemSql(items[2], "ds-b", {}, now), "size_m2 >= 10");
  assert.equal(X.filterItemSql(items[3], "ds-b", {}, now), "t < '17:00'");
  const m = X.read({ pages: {}, layouts: {}, dataSources: { ds: { id: "ds", type: "WEB_MAP", itemId: "wm" } }, widgets: { f: w } });
  const sources = X.filterSources(m, m.widgets.f);
  assert.deepEqual([...sources.keys()], ["xbf:f:ds-a", "xbf:f:ds-b"]);
  assert.deepEqual(sources.get("xbf:f:ds-b").items.map(f => f.name), ["Big", "Odd"]);
  assert.equal(X.filterWhere(m.widgets.f, sources.get("xbf:f:ds-b"), new Set([2, 3]), {}, now), "(size_m2 >= 10) AND (t < '17:00')");
  assert.equal(X.filterWhere(m.widgets.f, sources.get("xbf:f:ds-a"), new Set([0, 2]), { 0: { a0: "elm" } }, now), "(UPPER(kind) = 'ELM') AND (area >= 10)");
});

test("the survey's other conditions as SQL: blanks, none of, not between, days before and after, a day picked in milliseconds", () => {
  const now = new Date(2026, 11, 22, 12, 0, 0);
  const c = (operator, answer) => X.queryClause({ field: "x", operator }, answer, now);
  assert.equal(c("STRING_OPERATOR_IS_BLANK"), "(x IS NULL OR x = '')");
  assert.equal(c("NUMBER_OPERATOR_IS_NOT_BLANK"), "x IS NOT NULL");
  assert.equal(c("STRING_OPERATOR_DOES_NOT_START_WITH", ["ab"]), "UPPER(x) NOT LIKE 'AB%'");
  assert.equal(c("NUMBER_OPERATOR_IS_NONE_OF", [1, 2]), "x NOT IN (1, 2)");
  assert.equal(c("NUMBER_OPERATOR_IS_NOT_BETWEEN", { from: 1, to: 2 }), "x NOT BETWEEN 1 AND 2");
  assert.equal(c("DATE_OPERATOR_IS_ON_OR_AFTER", ["YESTERDAY"]), "x >= TIMESTAMP '2026-12-21 00:00:00'");
  assert.equal(c("DATE_OPERATOR_IS_ON_OR_BEFORE", ["TOMORROW"]), "x <= TIMESTAMP '2026-12-23 23:59:59'");
  // A picked day is the author's midnight in milliseconds: 06:00 UTC (UTC−6) and 21:00 UTC the day before (UTC+3) are both 1 January.
  assert.equal(c("DATE_OPERATOR_IS_ON", [Date.UTC(2025, 0, 1, 6)]), "x BETWEEN TIMESTAMP '2025-01-01 00:00:00' AND TIMESTAMP '2025-01-01 23:59:59'");
  assert.equal(c("DATE_OPERATOR_IS_ON", [Date.UTC(2024, 11, 31, 21)]), "x BETWEEN TIMESTAMP '2025-01-01 00:00:00' AND TIMESTAMP '2025-01-01 23:59:59'");
  assert.equal(c("DATE_OPERATOR_IS_IN", ["THIS_YEAR"]), "x >= TIMESTAMP '2026-01-01 00:00:00' AND x < TIMESTAMP '2027-01-01 00:00:00'");
  assert.equal(c("DATE_OPERATOR_IS_IN_THE_LAST", { amount: 1, unit: "MONTH" }).replace(/ \d\d:\d\d:\d\d/g, ""), "x BETWEEN TIMESTAMP '2026-11-22' AND TIMESTAMP '2026-12-22'");
  assert.equal(c("DATE_OPERATOR_IS_IN_THE_LAST", null), "", "no amount, no clause");
  // An empty or zero amount is no answer, not "the last 0 years" that hid every row (ux review 20).
  assert.equal(c("DATE_OPERATOR_IS_IN_THE_LAST", { amount: "", unit: "YEAR" }), "", "an empty amount, no clause");
  assert.equal(c("DATE_OPERATOR_IS_IN_THE_LAST", { amount: "0", unit: "YEAR" }), "", "zero, no clause");
  assert.match(c("DATE_OPERATOR_IS_IN_THE_LAST", { amount: 100000, unit: "YEAR" }), /BETWEEN TIMESTAMP '0001-01-01 00:00:00' AND/, "a huge amount stops at year 1");
  assert.match(c("DATE_OPERATOR_IS_IN_THE_NEXT", { amount: 1e300, unit: "DAY" }), /AND TIMESTAMP '9999-12-31 23:59:59'$/, "and at 9999 the other way");
  assert.match(c("DATE_OPERATOR_IS_IN_THE_LAST", { amount: 2000, unit: "YEAR" }), /TIMESTAMP '00\d\d-/, "a year under 1000 is four digits");
  assert.throws(() => c("DATE_OPERATOR_IS_IN_THE_LAST", { amount: 1, unit: "FORTNIGHT" }));
});

test("a Print template's settings for the reader: what it offers and starts with, the widget's common ones unless it overrides them", () => {
  const common = { enableTitle: true, enableQuality: true, enableMapPrintExtents: true, enableOutputSpatialReference: false,
    printExtentType: "SET MAP SCALE", outScale: 5000, exportOptions: { dpi: 150 }, wkid: 102100 };
  const t = { label: "A4 Landscape", layout: "A4 Landscape", overrideCommonSetting: false, enableAuthor: true, enableCopyright: false,
    enableLegend: true, legendEnabled: false, enableScalebarUnit: true, enableOutputSpatialReference: true, wkid: 2193,
    enableQuality: false, exportOptions: { dpi: 300 }, layoutOptions: { authorText: "Survey team", scalebarUnit: "Meters" } };
  const o = X.printTemplateOptions(t, common);
  assert.deepEqual([o.author, o.authorText, o.copyright, o.legend, o.legendOn, o.unit, o.unitValue], [true, "Survey team", false, true, false, true, "Meters"]);
  assert.deepEqual([o.quality, o.dpi, o.sr, o.wkid, o.extent, o.extentType, o.scale], [true, 150, false, 102100, true, "SET MAP SCALE", 5000], "the common settings win");
  const own = X.printTemplateOptions({ ...t, overrideCommonSetting: true }, common);
  assert.deepEqual([own.quality, own.dpi, own.sr, own.wkid, own.extent], [false, 300, true, 2193, false], "an overriding template keeps its own");
  assert.equal(X.printOptions({ config: { commonSetting: common, printCustomTemplate: [t] } }).templates[0].options.author, true);
  const sized = X.printTemplateOptions({ ...t, enableMapSize: true, exportOptions: { dpi: 96, width: 640, height: 480 } }, common);
  assert.deepEqual([sized.dpi, sized.width, sized.height], [150, 640, 480], "a common DPI leaves the template's map size standing");
  const json = X.printWebMap({ extent: [1, 2, 3, 4], layers: [], title: "Plan", author: "Survey team", unit: "Meters", legend: false, scale: 5000, outWkid: 2193 });
  assert.deepEqual(json.mapOptions.spatialReference, { wkid: 2193 });
  assert.deepEqual(json.mapOptions.extent.spatialReference, { wkid: 102100 }, "the extent stays in the view's reference");
  assert.equal(json.mapOptions.scale, 5000);
  assert.deepEqual(json.layoutOptions, { titleText: "Plan", authorText: "Survey team", scaleBarOptions: { metricUnit: "esriMeters", nonMetricUnit: "esriFeet" }, legendOptions: { operationalLayers: [] } });
  assert.deepEqual(X.printWebMap({ extent: [1, 2, 3, 4], layers: [] }).layoutOptions, { titleText: "" }, "nothing asked, nothing sent");
  // The north arrow (step 32): offered where the template says, on unless its overrides turn it off, alone or in a group.
  assert.deepEqual([o.north, o.northOn], [false, true], "not offered where the template does not say");
  const arrow = X.printTemplateOptions({ ...t, enableNorthArrow: true, layoutOptions: { elementOverrides: { "North Arrow": { type: "CIMMarkerNorthArrow", visible: false } } } }, common);
  assert.deepEqual([arrow.north, arrow.northOn], [true, false]);
  const grouped = X.printTemplateOptions({ ...t, enableNorthArrow: true, layoutOptions: { elementOverrides: { "Scale & Arrow": { type: "CIMGroupElement", visible: true,
    elements: [{ type: "CIMScaleLine", visible: true }, { type: "CIMMarkerNorthArrow", visible: false }] } } } }, common);
  assert.equal(grouped.northOn, false, "inside a group");
  assert.deepEqual(X.printWebMap({ extent: [1, 2, 3, 4], layers: [], north: false }).layoutOptions.elementOverrides,
    { "North Arrow": { name: "North Arrow", type: "CIMMarkerNorthArrow", visible: false } });
  assert.equal(X.printWebMap({ extent: [1, 2, 3, 4], layers: [], north: true }).layoutOptions.elementOverrides, undefined, "on is the layout's own");
});

test("Near Me's summary analysis: a statistic of one field, read, worked out and written (step 22)", () => {
  const sum = { fieldLabel: "Total Area", summaryFieldInfo: { name: "Total Area", parts: [{ type: "FUNCTION", exp: "SUM" }, { type: "OPERATOR", exp: "(" },
    { type: "FIELD", exp: "{hectares}", jimuFieldName: "hectares" }, { type: "OPERATOR", exp: ")" }, { type: "OPERATOR", exp: "+" }, { type: "STRING", exp: "\" hectares\"" }],
    numberFormat: { useGrouping: true, minimumFractionDigits: 0, maximumFractionDigits: 0 } } };
  const count = X.nearSummaryEntry("COUNT", "OBJECTID", "", "ds_1");
  const odd = { fieldLabel: "x", summaryFieldInfo: { parts: [{ type: "FIELD", exp: "{a}" }] } };
  const f = X.nearSummaryFields([sum, count, odd, null]);
  assert.equal(f.length, 2, "an expression of another shape is passed over");
  assert.deepEqual(f[0], { label: "Total Area", stat: "SUM", field: "hectares", suffix: " hectares", format: { useGrouping: true, minimumFractionDigits: 0, maximumFractionDigits: 0 } });
  assert.equal(f[1].label, "COUNT({OBJECTID})");
  assert.equal(count.summaryFieldInfo.parts[2].dataSourceId, "ds_1");
  const rows = [{ attributes: { hectares: 2.5, OBJECTID: 1 } }, { attributes: { hectares: null, OBJECTID: 2 } }, { attributes: { hectares: "4", OBJECTID: 3 } }];
  assert.deepEqual(X.nearSummaryOf(rows, f), [6.5, 3]);
  assert.deepEqual(X.nearSummaryOf([], f), [null, 0], "nothing found: no total, a count of none");
  assert.deepEqual(X.nearSummaryStatistics(f), [{ statisticType: "sum", onStatisticField: "hectares", outStatisticFieldName: "s0" },
    { statisticType: "count", onStatisticField: "OBJECTID", outStatisticFieldName: "s1" }]);
  const w = { config: { configInfo: { ds: { analysisSettings: { layersInfo: [{ label: "Crops", useDataSource: { dataSourceId: "ds-0" },
    analysisInfo: { analysisType: "summary", summaryFields: [sum] } }] } } } } };
  const l = X.nearMeOptions(w, "ds").layers[0];
  assert.equal(l.type, "summary");
  assert.equal(l.summary[0].field, "hectares");
});

test("step 25: a date-only clause is a date's, a date and time picker's moment is compared to the minute", () => {
  const now = new Date(2026, 11, 22, 12, 0, 0);
  const c = (operator, answer) => X.queryClause({ field: "d", operator }, answer, now);
  assert.equal(c("DATE_ONLY_OPERATOR_IS_AFTER", ["TODAY"]), "d > TIMESTAMP '2026-12-22 23:59:59'");
  assert.equal(c("DATE_ONLY_OPERATOR_IS_ON", ["2026-03-04"]), "d BETWEEN TIMESTAMP '2026-03-04 00:00:00' AND TIMESTAMP '2026-03-04 23:59:59'");
  assert.throws(() => c("TIME_ONLY_OPERATOR_IS_BEFORE", ["17:00"]), /not a condition/, "a time of day keeps the stored SQL");
  // The reader's own 10:30, sent as UTC: the expected text is built the same way, so it holds in any zone.
  const at = new Date(2026, 11, 22, 10, 30);
  const u = d => `TIMESTAMP '${d.toISOString().slice(0, 10)} ${d.toISOString().slice(11, 19)}'`;
  assert.equal(c("DATE_OPERATOR_IS_BEFORE", ["2026-12-22T10:30"]), `d < ${u(at)}`);
  assert.equal(c("DATE_OPERATOR_IS_ON", ["2026-12-22T10:30"]), `d BETWEEN ${u(at)} AND ${u(new Date(at.getTime() + 59e3))}`);
  assert.equal(c("DATE_OPERATOR_IS_BETWEEN", { from: "2026-12-22T10:30", to: "2026-12-23" }), `d BETWEEN ${u(at)} AND TIMESTAMP '2026-12-23 23:59:59'`);
});

test("step 25: an asking clause opens with what the author put in it", () => {
  const now = new Date(2026, 11, 22, 9, 0);
  const ask = (operator, value, editor = "DATE_PICKER", source = "USER_INPUT") =>
    X.askingClauses([{ type: "SINGLE", jimuFieldName: "f", operator, displayType: "USE_ASK_FOR_VALUE", valueOptions: { sourceType: source, inputEditor: editor, value } }])[0];
  assert.equal(X.askOpening(ask("DATE_OPERATOR_IS_ON", [{ value: "TODAY", label: "Today" }]), now), "2026-12-22");
  assert.equal(X.askOpening(ask("DATE_ONLY_OPERATOR_IS_ON", [{ value: "YESTERDAY" }]), now), "2026-12-21");
  assert.equal(X.askOpening(ask("DATE_OPERATOR_IS_ON", [{ value: "TODAY" }], "DATE_TIME_PICKER"), now), "2026-12-22T00:00");
  assert.deepEqual(X.askOpening(ask("DATE_OPERATOR_IS_BETWEEN", [{ value: "YESTERDAY" }, { value: "TODAY" }], "DOUBLE_DATE_PICKER"), now), { from: "2026-12-21", to: "2026-12-22" });
  assert.deepEqual(X.askOpening(ask("DATE_OPERATOR_IS_IN_THE_LAST", [{ value: null, label: "WEEK" }], "NUMBER_LIST_SELECTOR"), now), { amount: "", unit: "WEEK" });
  assert.deepEqual(X.askOpening(ask("DATE_OPERATOR_IS_IN_THE_NEXT", [{ value: 30, label: "DAY" }], "NUMBER_LIST_SELECTOR"), now), { amount: "30", unit: "DAY" });
  assert.equal(X.askOpening(ask("STRING_OPERATOR_IS", null, "TEXT_BOX"), now), "");
  assert.equal(X.askOpening(ask("STRING_OPERATOR_IS", [{ value: "Elm" }], "TEXT_BOX"), now), "Elm");
  assert.deepEqual(X.askOpening(ask("STRING_OPERATOR_IS_ANY_OF", [{ value: "a" }, { value: "b" }], "MULTIPLE_SELECT", "UNIQUE"), now), ["a", "b"]);
  // A predefined list is what may be chosen, not what is chosen.
  assert.equal(X.askOpening(ask("STRING_OPERATOR_IS", [{ value: "a" }, { value: "b" }], "SIMPLE_SELECT", "USER_INPUT_PREDEFINED"), now), "");
  // The number and unit asked are an answer queryClause reads.
  assert.match(X.queryClause(ask("DATE_OPERATOR_IS_IN_THE_LAST", null, "NUMBER_LIST_SELECTOR"), { amount: "2", unit: "WEEK" }, now), /^f BETWEEN TIMESTAMP '2026-12-0[78] /);
});

test("step 25: a list narrowed by the other answers (cascade ALL) or the earlier ones (PREVIOUS)", () => {
  const parts = [["region", ""], ["city", "PREVIOUS"], ["street", "ALL"]].map(([f, cascade]) => ({ type: "SINGLE", jimuFieldName: f,
    operator: "STRING_OPERATOR_IS", displayType: "USE_ASK_FOR_VALUE", valueOptions: { sourceType: "UNIQUE", inputEditor: "SIMPLE_SELECT", value: null },
    askForValueOptions: { cascade: cascade || "NONE" } }));
  const asks = X.askingClauses(parts);
  assert.deepEqual(asks.map(a => a.cascade), ["", "PREVIOUS", "ALL"]);
  const answers = { a0: "North", a1: "Oslo", a2: "Main" };
  assert.equal(X.cascadeWhere(asks, "a0", answers), "");
  assert.equal(X.cascadeWhere(asks, "a1", answers), "UPPER(region) = 'NORTH'");
  assert.equal(X.cascadeWhere(asks, "a2", answers), "(UPPER(region) = 'NORTH') AND (UPPER(city) = 'OSLO')");
  assert.equal(X.cascadeWhere(asks, "a1", { a2: "Main" }), "", "a later answer does not narrow a PREVIOUS list");
});

test("step 25: a filter's icon is kept as an SVG with the author's colour, and anything else is not", () => {
  const w = { config: { filterItems: [
    { name: "A", icon: { svg: "<svg xmlns='http://www.w3.org/2000/svg'><path d='M0 0h1'/></svg>", properties: { color: "#c00", size: 14 } }, sqlExprObj: { sql: "1=1" } },
    { name: "B", icon: { svg: "<img src=x onerror=alert(1)>", properties: {} }, sqlExprObj: { sql: "1=1" } },
    { name: "C", icon: { svg: "<svg/>", properties: { color: "red;background:url(x)", size: 400 } }, sqlExprObj: { sql: "1=1" } },
  ] } };
  const items = X.filterItems(w);
  assert.deepEqual(items[0].icon && [items[0].icon.color, items[0].icon.size], ["#c00", 14]);
  assert.equal(items[1].icon, null);
  assert.deepEqual([items[2].icon.color, items[2].icon.size], ["", 48]);
});

test("step 26: a Select's layers with an expression in mapInfo are selected by their attributes", () => {
  const model = { dataSources: { ds: { type: "WEB_MAP", itemId: "m1" } }, widgets: {} };
  const asking = { type: "SINGLE", jimuFieldName: "name", operator: "STRING_OPERATOR_IS", displayType: "USE_ASK_FOR_VALUE", valueOptions: { sourceType: "USER_INPUT", inputEditor: "TEXT_BOX", value: null } };
  const fixed = { type: "SINGLE", jimuFieldName: "h", operator: "NUMBER_OPERATOR_IS_AT_LEAST", displayType: "NONE", valueOptions: { value: [{ value: 5 }] } };
  const w = { config: { mapInfo: {
    "map-ds": { enableAttributeSelection: true, dataSourceItems: [
      { useDataSource: { dataSourceId: "ds-a", rootDataSourceId: "ds" }, sqlHint: "By name", sqlExpression: { logicalOperator: "OR", parts: [asking, fixed], sql: "" } },
      { useDataSource: { dataSourceId: "ds-b", rootDataSourceId: "ds" }, sqlExpression: null },
      { useDataSource: { dataSourceId: "ds-c", rootDataSourceId: "ds" }, sqlExpression: { logicalOperator: "AND", parts: [fixed], sql: "h >= 5" } }] },
    "map2-ds": { enableAttributeSelection: false, dataSourceItems: [{ useDataSource: { dataSourceId: "ds-d", rootDataSourceId: "ds" }, sqlExpression: { parts: [fixed], sql: "h >= 5" } }] } } } };
  const list = X.selectAttributes(model, w);
  assert.deepEqual(list.map(e => [e.layer, e.hint, e.asks.length]), [["a", "By name", 1], ["c", "", 0]]);
  assert.equal(X.selectAttributeWhere(list[0], {}), "h >= 5", "unanswered: only what it always carries");
  assert.equal(X.selectAttributeWhere(list[0], { a0: "Elm" }), "(UPPER(name) = 'ELM') OR (h >= 5)");
  assert.equal(X.selectAttributeWhere(list[1]), "h >= 5", "a stored SQL that stands is used as it is");
});

test("step 27: a query's spatial filter is on unless it says off, and a filter by other layers' selections is read", () => {
  // No `useSpatialFilter` written at all, as 339 of the survey's queries: the types it names are offered.
  assert.deepEqual(X.querySpatial({ spatialFilterTypes: ["CurrentMapExtent"] }).extent, true);
  assert.equal(X.querySpatial({ spatialFilterTypes: [] }), null);
  const q = { spatialRelationUseDataSources: [{ dataSourceId: "ds-a-selection", mainDataSourceId: "ds-a", rootDataSourceId: "ds", dataViewId: "selection" }],
    spatialRelations: ["within", "contains", "bogus"], spatialRelationEnableBuffer: true, spatialRelationBufferDistance: 3, spatialRelationBufferUnit: "Feet" };
  const sp = X.querySpatial(q);
  assert.deepEqual([sp.extent, sp.shapes], [false, []]);
  assert.deepEqual(sp.relation.uses, [{ dataSourceId: "ds-a", mainDataSourceId: "ds-a", rootDataSourceId: "ds" }]);
  assert.deepEqual(sp.relation.rels.map(r => [r.key, r.rel]), [["Contains", "esriSpatialRelWithin"], ["Within", "esriSpatialRelContains"]]);
  assert.deepEqual(sp.relation.buffer, { distance: 3, unit: "Feet" });
  assert.deepEqual(X.queryRelation({ spatialRelationUseDataSources: [{ dataSourceId: "ds-b-selection", rootDataSourceId: "ds" }] }).rels.map(r => r.key), ["Intersects"]);
  assert.equal(X.querySpatial({ useSpatialFilter: false, ...q }), null, "said off, it is off");
});

test("a typed number is read as the page's language writes numbers, and nothing but digits and one mark is one (ux review 20)", () => {
  const v = (x, l) => X.typedNumber(x, l).value;
  assert.equal(v("1,5", "tr"), 1.5, "the Turkish decimal comma");
  assert.equal(v("1.250", "tr"), 1250, "a Turkish grouping point");
  assert.equal(v("1,250", "en"), 1250);
  assert.equal(v("12,5", "en"), 12.5, "one comma not before three digits is a decimal mark still");
  assert.equal(v("\u0661\u0660", "ar"), 10, "Arabic-Indic digits");
  assert.equal(v("\u0661\u0660", "en"), 10, "in every language");
  assert.equal(v("1,000,000", "tr"), 1000000);
  assert.equal(v("\u22125", "en"), -5, "a minus sign");
  for (const no of ["0x5", "5e0", "abc", "12.5.3", ""]) assert.ok(Number.isNaN(v(no, "en")), no);
  assert.equal(X.typedNumber("1,250", "en").reread, true);
  assert.equal(X.typedNumber("12.50", "en").reread, false);
});

test("a Draw offers snapping, the measurement while drawing and a file in and out only where it says so (§5.35 step 29)", () => {
  const plain = X.drawOptions({ config: {} });
  assert.deepEqual([plain.snap, plain.tip, plain.importing, plain.exporting], [null, null, false, false], "no drawOptions, none of them");
  const o = X.drawOptions({ config: { drawOptions: { snappingMode: "Flexible", featureToFeatureEnabled: true, defaultFeatureToFeatureEnabled: false,
    tooltipEnabled: true, defaultTooltipEnabled: true, enableImport: true, enableExport: true } } });
  assert.deepEqual(o.snap, { on: false, fixed: false });
  assert.deepEqual(o.tip, { on: true, fixed: false });
  assert.equal(o.importing && o.exporting, true);
  const fixed = X.drawOptions({ config: { drawOptions: { snappingMode: "Prescriptive", featureToFeatureEnabled: true, defaultFeatureToFeatureEnabled: true, tooltipEnabled: false } } });
  assert.deepEqual(fixed.snap, { on: true, fixed: true }, "Prescriptive fixes it at its default");
  assert.equal(fixed.tip, null);
});

test("a drawing read from a file keeps what Draw draws and nothing else (§5.35 step 29)", () => {
  assert.deepEqual(X.drawingFromFile({ kind: "circle", colour: "#C62828", width: 5, fill: 0.45 }, "Polygon"),
    { kind: "circle", colour: "#c62828", width: 4, fill: 0.45, shape: "circle" }, "the nearest width");
  assert.deepEqual(X.drawingFromFile({ kind: "circle" }, "LineString"), { kind: "polyline", colour: "#00796b", width: 2, fill: 0.15, shape: "circle" },
    "a kind that does not draw the geometry is the geometry's own");
  assert.deepEqual(X.drawingFromFile({ kind: "text", text: "  Gate  ", shape: "square", colour: "red" }, "Point"),
    { kind: "text", colour: "#00796b", width: 2, fill: 0.15, shape: "square", text: "Gate" });
  assert.equal(X.drawingFromFile({ kind: "text", text: " " }, "Point"), null, "a text with no words");
  assert.equal(X.drawingFromFile({}, "GeometryCollection"), null);
  assert.equal(X.drawingFromFile(null, "Point").kind, "point");
  assert.equal(X.drawingFromFile({ fill: null }, "Polygon").fill, 0.15, "null is not none");
});

test("an Edit offers snapping and the measurement while drawing where it says so, and searches its templates (§5.35 step 30)", () => {
  const plain = X.editOptions({ config: {} });
  assert.deepEqual([plain.snapSelf, plain.snapFeatures, plain.tip, plain.templateFilter], [null, null, null, false]);
  const o = X.editOptions({ config: { selfSnapping: true, defaultSelfEnabled: false, featureSnapping: true, defaultFeatureEnabled: true,
    snapSettingMode: "FLEXIBLE", tooltip: true, defaultTooltipEnabled: true, templateFilter: true, relatedRecords: true } });
  assert.deepEqual(o.snapSelf, { on: false, fixed: false });
  assert.deepEqual(o.snapFeatures, { on: true, fixed: false });
  assert.deepEqual(o.tip, { on: true, fixed: false });
  assert.equal(o.templateFilter && o.related, true);
  assert.deepEqual(X.editOptions({ config: { featureSnapping: true, snapSettingMode: "PRESCRIPTIVE" } }).snapFeatures, { on: false, fixed: true });
});

test("a layer's templates are each a way to add a feature; the server's one plain template is the layer itself (§5.35 step 30)", () => {
  assert.deepEqual(X.editTemplates({ templates: [{ name: "ci_trees", prototype: { attributes: {} } }] }, "Trees"),
    [{ name: "Trees", description: "", attributes: {}, type: null, plain: true }]);
  assert.deepEqual(X.editTemplates({}, "Trees")[0].name, "Trees");
  const two = X.editTemplates({ types: [{ id: 1, templates: [{ name: "Oak", description: "A broadleaf", prototype: { attributes: { kind: 1 } } }] }],
    templates: [{ name: "Unknown", prototype: { attributes: { kind: null } } }] }, "Trees");
  assert.deepEqual(two.map(x => [x.name, x.type, x.attributes]), [["Oak", 1, { kind: 1 }], ["Unknown", null, { kind: null }]]);
  assert.equal(two[0].description, "A broadleaf");
});

test("an Elevation Profile's lines to choose from, one or several, and no tool ready when it opens (§5.35 step 37)", () => {
  const o = X.elevationOptions({ config: { generalSettings: { isSelectToolActive: true, isDrawToolActive: false }, configInfo: { ds_1: {
    profileSettings: { layers: [{ layerId: "ds_1-op-roads" }, { layerId: "other-trails" }, { layerId: "" }], selectionModeOptions: { selectionMode: "single" } } } } } }, "ds_1");
  assert.deepEqual(o.select, { layers: ["op-roads", "other-trails"], multiple: false });
  assert.ok(!("drawFirst" in o) && !("selectFirst" in o), "INFERRED (qq): neither tool takes the map's clicks on opening");
  assert.deepEqual(X.elevationOptions({}, "ds_1").select, { layers: [], multiple: true }, "several unless the widget says one");
  assert.deepEqual(X.joinLines([[[0, 0], [1, 0]], [[1, 0], [2, 0]]]), [[0, 0], [1, 0], [2, 0]], "end to start: the shared point once");
  assert.deepEqual(X.joinLines([[[0, 0], [1, 0]], [[2, 0], [1, 0]]]), [[0, 0], [1, 0], [2, 0]], "the next turned round");
  assert.deepEqual(X.joinLines([[[1, 0], [0, 0]], [[1, 0], [2, 0]]]), [[0, 0], [1, 0], [2, 0]], "the first turned round");
  const apart = X.joinLines([[[0, 0], [1, 0]], [[5, 0], [6, 0]]]);
  assert.deepEqual([...apart], [[0, 0], [1, 0], [5, 0], [6, 0]], "apart: joined by a straight step");
  // The step put in is kept, with any of lines joined before, so the profile can say it crossed it (step 62).
  assert.deepEqual(apart.bridges, [[[1, 0], [5, 0]]]);
  assert.equal(X.joinLines([[[0, 0], [1, 0]], [[1, 0], [2, 0]]]).bridges, undefined, "lines that meet have none");
  assert.deepEqual(X.joinLines([apart, [[9, 0], [8, 0]]]).bridges, [[[1, 0], [5, 0]], [[6, 0], [8, 0]]], "carried from a joined line");
  assert.deepEqual(X.joinLines([[[0, 0]]]), []);
});

test("Add Data's renaming, export formats and item types, as the widget says (§5.35 step 38)", () => {
  const o = X.addDataOptions({ config: { disableRenaming: true, notAllowedExportFormat: ["JSON", "Item", "kml"], displayedItemTypeCategories: ["Tile Layer", "Table"] } });
  assert.deepEqual([o.rename, o.exports, o.types], [false, ["CSV", "GeoJSON"], ["GeoJson", "CSV", "KML"]]);
  assert.deepEqual(X.addDataOptions({ config: { disableExport: true } }).exports, []);
  // Step 75: "Item" is the export to the reader's own content; refused by name, or with every export.
  assert.deepEqual([o.toItem, X.addDataOptions({}).toItem, X.addDataOptions({ config: { notAllowedExportFormat: ["item"] } }).toItem,
    X.addDataOptions({ config: { disableExport: true } }).toItem], [false, true, false, false]);
  assert.match(X.addDataQuery({ type: "PUBLIC" }, "x", {}, ["CSV"]), /^\(type:"CSV"\) access:public x$/);
});

/** Little-endian and big-endian writers for building a shapefile, a dBASE table and a zip by hand. */
function bytes(n) { const b = new ArrayBuffer(n); return { b, dv: new DataView(b), u8: new Uint8Array(b) }; }
function shp(records) {
  const bodies = records.map(r => r);
  const total = 100 + bodies.reduce((a, r) => a + 8 + r.byteLength, 0);
  const { b, dv, u8 } = bytes(total);
  dv.setInt32(0, 9994, false); dv.setInt32(24, total / 2, false); dv.setInt32(28, 1000, true);
  let at = 100;
  bodies.forEach((r, i) => { dv.setInt32(at, i + 1, false); dv.setInt32(at + 4, r.byteLength / 2, false); u8.set(new Uint8Array(r), at + 8); at += 8 + r.byteLength; });
  return b;
}
function point(x, y) { const { b, dv } = bytes(20); dv.setInt32(0, 1, true); dv.setFloat64(4, x, true); dv.setFloat64(12, y, true); return b; }
function poly(type, rings) {
  const n = rings.reduce((a, r) => a + r.length, 0);
  const { b, dv } = bytes(44 + rings.length * 4 + n * 16);
  dv.setInt32(0, type, true); dv.setInt32(36, rings.length, true); dv.setInt32(40, n, true);
  let k = 0, at = 44 + rings.length * 4;
  rings.forEach((r, i) => { dv.setInt32(44 + i * 4, k, true); k += r.length; for (const [x, y] of r) { dv.setFloat64(at, x, true); dv.setFloat64(at + 8, y, true); at += 16; } });
  return b;
}

test("a shapefile's points, lines and polygons, with a polygon's hole in the ring that holds it", () => {
  const cw = [[0, 0], [0, 10], [10, 10], [10, 0], [0, 0]], hole = [[2, 2], [4, 2], [4, 4], [2, 4], [2, 2]], far = [[20, 0], [20, 5], [25, 5], [25, 0], [20, 0]];
  const g = X.shpGeometries(shp([point(32.8, 39.9), poly(3, [[[0, 0], [1, 1]], [[2, 2], [3, 3]]]), poly(5, [cw, hole, far]), new Int32Array([0]).buffer]));
  assert.deepEqual(g[0], { type: "Point", coordinates: [32.8, 39.9] });
  assert.deepEqual(g[1], { type: "MultiLineString", coordinates: [[[0, 0], [1, 1]], [[2, 2], [3, 3]]] });
  assert.equal(g[2].type, "MultiPolygon");
  assert.equal(g[2].coordinates.length, 2, "two outer rings");
  assert.equal(g[2].coordinates[0].length, 2, "the hole in the first, which holds it");
  assert.ok(!X.ringClockwise(g[2].coordinates[0][0]) && X.ringClockwise(g[2].coordinates[0][1]), "outer anticlockwise, hole clockwise, as GeoJSON has them");
  assert.equal(g[3], null, "a null shape keeps its place");
  assert.equal(X.shpGeometries(new ArrayBuffer(120)), null);
});

test("a dBASE table: text, numbers, logicals and dates, a deleted row kept as null", () => {
  const fields = [["NAME", "C", 10], ["POP", "N", 8], ["OK", "L", 1], ["DAY", "D", 8]];
  const rowLen = 1 + fields.reduce((a, f) => a + f[2], 0), headLen = 32 + fields.length * 32 + 1;
  const rows = [" Çankaya   " + "   12345" + "T" + "20261222", "*" + "x".repeat(rowLen - 1), " Ulus      " + "        " + "?" + "        "];
  const { b, dv, u8 } = bytes(headLen + rows.length * rowLen + 1);
  u8[0] = 3; dv.setUint32(4, rows.length, true); dv.setUint16(8, headLen, true); dv.setUint16(10, rowLen, true);
  fields.forEach(([n, t, l], i) => { const at = 32 + i * 32; for (let k = 0; k < n.length; k++) u8[at + k] = n.charCodeAt(k); u8[at + 11] = t.charCodeAt(0); u8[at + 16] = l; });
  u8[headLen - 1] = 0x0d;
  const enc = new TextEncoder();
  rows.forEach((r, i) => { const e = enc.encode(r); u8.set(e.subarray(0, rowLen), headLen + i * rowLen); });
  // "Ç" is two bytes in UTF-8, so the name field is read from a row one byte longer; written here as Latin-1 instead.
  const latin = new Uint8Array(rowLen); for (let k = 0; k < rowLen; k++) latin[k] = rows[0].charCodeAt(k); u8.set(latin, headLen);
  const t = X.dbfTable(b, x => new TextDecoder("windows-1252").decode(x));
  assert.deepEqual(t.fields.map(f => f.name), ["NAME", "POP", "OK", "DAY"]);
  assert.deepEqual(t.rows[0], { NAME: "Çankaya", POP: 12345, OK: true, DAY: "2026-12-22" });
  assert.equal(t.rows[1], null);
  assert.deepEqual(t.rows[2], { NAME: "Ulus", POP: null, OK: null, DAY: null });
  assert.deepEqual(["UTF-8", "1254", "ANSI 1254", "ISO-8859-9", "8859_1", "", "OEM"].map(X.dbfEncoding),
    ["utf-8", "windows-1254", "windows-1254", "iso-8859-9", "iso-8859-1", null, null]);
});

test("a .prj read for what this page can draw: degrees, Web Mercator, UTM, or an EPSG code or definition for the server", () => {
  assert.deepEqual(X.prjSystem('GEOGCS["GCS_WGS_1984",DATUM["D_WGS_1984",SPHEROID["WGS_1984",6378137.0,298.257223563]],PRIMEM["Greenwich",0.0],UNIT["Degree",0.0174532925199433]]'), { degrees: true });
  assert.deepEqual(X.prjSystem('PROJCS["WGS_1984_Web_Mercator_Auxiliary_Sphere",GEOGCS["GCS_WGS_1984"],PROJECTION["Mercator_Auxiliary_Sphere"]]'), { mercator: true });
  assert.deepEqual(X.prjSystem('PROJCS["WGS_1984_UTM_Zone_36N",GEOGCS["GCS_WGS_1984"],PROJECTION["Transverse_Mercator"]]'), { utm: 36, south: false });
  assert.deepEqual(X.prjSystem('PROJCS["ETRS89 / UTM zone 33S",GEOGCS["ETRS89"],AUTHORITY["EPSG","25833"]]'), { utm: 33, south: true });
  assert.deepEqual(X.prjSystem('PROJCS["TUREF / TM30",GEOGCS["TUREF",AUTHORITY["EPSG","5252"]],AUTHORITY["EPSG","5254"]]'), { epsg: 5254 }, "the outermost code is the system's own");
  assert.deepEqual(X.prjSystem('PROJCS["ITRF96_3deg_TM_30",GEOGCS["GCS_ITRF_1996"]]'), { wkt: 'PROJCS["ITRF96_3deg_TM_30",GEOGCS["GCS_ITRF_1996"]]' }, "no code: sent by its definition");
  assert.equal(X.prjSystem("not a projection"), null);
  assert.equal(X.prjSystem(""), null);
  assert.ok(X.looksLikeDegrees([{ type: "Point", coordinates: [32, 39] }]) && !X.looksLikeDegrees([{ type: "Point", coordinates: [500000, 4400000] }]));
  assert.deepEqual(X.mapCoordinates({ type: "LineString", coordinates: [[1, 2, 9], [3, 4]] }, ([x, y]) => [y, x]), { type: "LineString", coordinates: [[2, 1, 9], [4, 3]] });
});

test("a zip's files from its directory, each shapefile with the files beside it", () => {
  const files = [["roads.SHP", "a"], ["roads.dbf", "bb"], ["roads.prj", "ccc"], ["__MACOSX/._roads.shp", "x"], ["dir/", ""], ["dir/wells.shp", "dd"]];
  const enc = new TextEncoder();
  const parts = [], central = [];
  let at = 0;
  for (const [name, body] of files) {
    const n = enc.encode(name), d = enc.encode(body);
    const { u8, dv } = bytes(30 + n.length + d.length);
    dv.setUint32(0, 0x04034b50, true); dv.setUint16(26, n.length, true); u8.set(n, 30); u8.set(d, 30 + n.length);
    const c = bytes(46 + n.length);
    c.dv.setUint32(0, 0x02014b50, true); c.dv.setUint32(20, d.length, true); c.dv.setUint32(24, d.length, true); c.dv.setUint16(28, n.length, true); c.dv.setUint32(42, at, true); c.u8.set(n, 46);
    parts.push(u8); central.push(c.u8); at += u8.length;
  }
  const cdLen = central.reduce((a, c) => a + c.length, 0);
  const end = bytes(22); end.dv.setUint32(0, 0x06054b50, true); end.dv.setUint16(10, files.length, true); end.dv.setUint32(12, cdLen, true); end.dv.setUint32(16, at, true);
  const all = new Uint8Array(at + cdLen + 22);
  let k = 0; for (const x of [...parts, ...central, end.u8]) { all.set(x, k); k += x.length; }
  const entries = X.zipEntries(all);
  assert.deepEqual(entries.map(e => e.name), ["roads.SHP", "roads.dbf", "roads.prj", "dir/wells.shp"]);
  assert.equal(new TextDecoder().decode(all.subarray(entries[2].start, entries[2].start + entries[2].size)), "ccc");
  const s = X.shapefilesIn(entries);
  assert.deepEqual(s.map(x => [x.name, !!x.dbf, !!x.prj, !!x.cpg]), [["roads", true, true, false], ["wells", false, false, false]]);
  assert.equal(X.zipEntries(new Uint8Array(40)), null);
});

test("an added layer's rows as CSV: points with their longitude and latitude first, formulas defused", () => {
  const csv = X.featuresCsv([{ point: [32.85, 39.92], attrs: { name: "A, B", n: 3 } }, { point: [33, 40], attrs: { name: "=1+1", extra: true } }]);
  assert.equal(csv, '\uFEFFlongitude,latitude,name,n,extra\r\n32.85,39.92,"A, B",3,\r\n33,40,"=1+1",,true\r\n');
  assert.equal(X.featuresCsv([{ attrs: { a: 1 } }]), "\uFEFFa\r\n1\r\n");
});

test("a Basemap Gallery's own list, where it is CUSTOM, by id and title in its order (§5.35 step 39)", () => {
  const list = [{ id: "a1", title: " Streets ", type: "Web Map" }, { id: "bad id!" }, { title: "no id" }, { id: "b2" }];
  assert.deepEqual(X.basemapGalleryOptions({ config: { basemapsType: "CUSTOM", customBasemaps: list } }).custom, [{ id: "a1", title: "Streets" }, { id: "b2", title: "" }]);
  assert.equal(X.basemapGalleryOptions({ config: { basemapsType: "ORGANIZATION", customBasemaps: list } }).custom, null, "the organisation's gallery");
  assert.equal(X.basemapGalleryOptions({ config: { basemapsType: "CUSTOM", customBasemaps: [] } }).custom, null, "an empty list is the organisation's gallery");
});

test("Coordinates: every system it lists, its units, decimals, separators and order (§5.35 step 40)", () => {
  const c = { coordinateDecimal: 2, showSeparators: false, displayOrder: "XY", coordinateSystem: [
    { wkid: "3857", displayUnit: "DEGREE_MINUTE_SECONDS", crs: { name: "WGS_1984_Web_Mercator_Auxiliary_Sphere" } },
    { wkid: 32636, displayUnit: "METER", crs: { name: "WGS_1984_UTM_Zone_36N" } },
    { wkid: 2193, displayUnit: "FOOT_US", crs: { name: "NZGD_2000_New_Zealand_Transverse_Mercator" }, datumWkid: 1565, transformForward: false },
    { wkid: 4617, crs: { name: "GCS_North_American_1983_CSRS" }, overrideGeneralSettings: true, coordinateDecimal: 4, showSeparators: true, displayOrder: "YX" }] };
  const [m, u, nz, geo] = X.coordinateSystems({ config: c });
  assert.deepEqual([m.how, m.unit, m.name], ["mercator", "dms", "Latitude and longitude"], "Web Mercator shown in degrees");
  assert.deepEqual([u.how, u.utm, u.unit], ["utm", { zone: 36, south: false }, "m"]);
  assert.deepEqual([nz.how, nz.unit, nz.name, nz.datum], ["server", "ftUS", "NZGD 2000 New Zealand Transverse Mercator", { wkid: 1565, forward: false }]);
  assert.deepEqual([geo.how, geo.geographic, geo.unit, geo.decimals, geo.lonFirst], ["server", true, "dd", 4, false], "a system's own settings");
  assert.equal(X.coordinateLine(m, [32.8597, -39.9321], "en"), "32° 51′ 34.92″ E, 39° 55′ 55.56″ S", "longitude first, as XY says");
  assert.equal(X.coordinateLine(u, [488123.456, 4421999.9], "en"), "x 488123.46 m  y 4421999.90 m", "no separators");
  assert.equal(X.coordinateLine(nz, [1000, 2000], "en"), "x 3280.83 US ft  y 6561.67 US ft");
  assert.equal(X.coordinateLine(geo, [32.8597, 39.9321], "en"), "39.9321° N, 32.8597° E");
  assert.equal(X.coordinateLine({ ...geo, unit: "ddm", decimals: null }, [32.5, 39.99999999], "en"), "40° 0.000′ N, 32° 30.000′ E", "a minute that rounds to sixty carries");
  assert.deepEqual([X.utmOfWkid(32736), X.utmOfWkid(25835), X.utmOfWkid(2960), X.utmOfWkid(2193)], [{ zone: 36, south: true }, { zone: 35, south: false }, { zone: 19, south: false }, null]);
});

test("a Near Me's search-area symbol, sketch colour and text styles (§5.35 step 64)", () => {
  assert.deepEqual(X.nearAreaStyle({ type: "esriSFS", color: { r: 220, g: 89, b: 0, a: 0.3 }, outline: { type: "esriSLS", color: { r: 220, g: 89, b: 0, a: 1 }, width: 1.5, style: "esriSLSDash" } }),
    { fill: "rgba(220,89,0,0.3)", stroke: "rgba(220,89,0,1)", width: 2, dash: [6, 4] });
  assert.equal(X.nearAreaStyle({ type: "esriSMS" }), null);
  assert.equal(X.nearSketchColour("rgba(0,0,0,0)"), null, "a transparent sketch colour leaves the page's own");
  assert.equal(X.nearSketchColour("#004ca3"), "#004ca3");
  assert.equal(X.nearTextStyle({ fontFamily: "Avenir Next", fontSize: "12px", fontColor: "var(--black)" }), "color:var(--black)", "the builder's default size says nothing; its theme colour is the page's");
  assert.equal(X.nearTextStyle({ fontColor: "var(--x);background:url(x)" }), "", "only a bare theme name is a colour");
  assert.equal(X.nearTextStyle({ fontBold: true, fontItalic: true, fontUnderline: true, fontSize: "16px", fontColor: "#c00" }), "font-weight:700;font-style:italic;text-decoration:underline;font-size:16px;color:#c00");
  const o = X.nearMeOptions({ config: { generalSettings: { highlightColor: "#033960", promptTextMsgStyleSettings: { fontBold: true } } } });
  assert.deepEqual([o.sketch, o.promptStyle, o.noneStyle, o.areaStyle], ["#033960", "font-weight:700", "", null]);
});

test("a Menu's and a Navigator's own look and icons (§5.35 step 65)", () => {
  const off = X.navVariant(false, { item: { default: { color: "#c00" } } }, null);
  assert.equal(off.item.default, "", "the advanced switch off says nothing");
  const v = X.navVariant(true, {
    item: { default: { color: "#c00", bg: "var(--light-100)", bold: true, size: 14 }, hover: { underline: true }, active: { icon: { color: "#fff", size: 18 } } },
    gutter: 8, root: { borderRadius: "6px" },
  }, { bg: "#eee", paddingX: 4, paddingY: 2, border: { width: "1px", color: "#999" } });
  assert.equal(v.item.default, "color:#c00;background:var(--light-100);font-weight:700;font-size:14px");
  assert.equal(v.item.hover, "text-decoration:underline");
  assert.equal(v.icon.active, "width:18px;height:18px;color:#fff;background-color:#fff");
  assert.deepEqual([v.list, v.root], ["gap:8px", "border-radius:6px"]);
  assert.equal(v.paper, "background:#eee;padding:2px 4px;border:1px solid #999");
  const bad = X.navVariant(true, { item: { default: { color: "red;} body{display:none", bg: "url(x)", size: "1px;x" } } }, { bg: "}*{" });
  assert.deepEqual([bad.item.default, bad.paper], ["", ""], "nothing an author wrote breaks out of its rule");
  const svg = '<svg viewBox="0 0 16 16"><path d="M1 1h14"/></svg>';
  assert.deepEqual(X.svgIcon({ svg, properties: { size: 20, color: "#ffffff" } }), { svg, css: "inline-size:20px;block-size:20px;color:#ffffff" });
  assert.deepEqual(X.svgIcon({ svg, properties: { size: 900, color: "red;x" } }), { svg, css: "" });
  assert.equal(X.svgIcon({ svg: "<script>alert(1)</script>" }).svg, "");
  assert.equal(X.svgIcon(null).svg, "");
});

test("a Share widget's own design (§5.35 step 66)", () => {
  const w = (d, p) => ({ config: { uiMode: "INLINE", inline: { design: d }, popup: p || {} } });
  const plain = X.shareDesign(w({ direction: "HORIZONTAL", hideLabel: true, btnRad: 0, btnColor: "", iconColor: "", size: "default", labelColor: "var(--dark)" }));
  assert.deepEqual([plain.down, plain.hideLabel, plain.size, plain.fill, plain.radius, plain.iconInk, plain.labelInk], [false, true, "default", "", "", "", "var(--dark)"],
    "no fill of its own: the page's own button, and its corners not applied");
  const dim = X.shareDesign(w({ btnRad: "5px", btnColor: "rgba(0,0,0,0.4)", iconColor: "", size: "sm" }));
  assert.deepEqual([dim.fill, dim.radius, dim.iconInk, dim.size], ["rgba(0,0,0,0.4)", "5px", "#000000", "sm"], "a light grey over white: a black icon reads better");
  const dark = X.shareDesign(w({ btnColor: "rgba(0,0,0,0.9)", iconColor: "default", size: "lg", direction: "VERTICAL" }));
  assert.deepEqual([dark.iconInk, dark.down, dark.size, dark.radius], ["#ffffff", true, "lg", "0px"]);
  assert.equal(X.shareDesign(w({ btnColor: "#1d4f91cc" })).iconInk, "#ffffff", "an eight-digit colour's alpha counts");
  assert.equal(X.shareDesign(w({ btnColor: "var(--primary)" })).iconInk, "", "a theme's colour cannot be read here: the page's own ink");
  assert.equal(X.shareDesign(w({ btnColor: "#000", iconColor: "white" })).iconInk, "white", "the author's icon colour is kept");
  const bad = X.shareDesign(w({ btnColor: "red;}body{x", btnRad: "5px;x", labelColor: "url(x)" }));
  assert.deepEqual([bad.fill, bad.radius, bad.labelInk], ["", "", ""]);
  const pop = X.shareDesign({ config: { uiMode: "POPUP", popup: { tooltip: " Share Site ", icon: { svg: '<svg viewBox="0 0 1 1"></svg>', properties: { size: 24, color: "#585858" } } } } });
  assert.deepEqual([pop.tooltip, pop.popupIcon.css], ["Share Site", "inline-size:24px;block-size:24px;color:#585858"]);
  assert.equal(X.shareDesign({}).size, "default");
});

test("a Widget Controller's own look (§5.35 step 67)", () => {
  const plain = X.controllerLook({ space: 0, advanced: false, card: { showLabel: false, avatar: { type: "primary", size: "default", shape: "circle" } } });
  assert.deepEqual([plain.space, plain.size, plain.icon, plain.shape, plain.indicator, plain.tooltip, plain.variant.item.default], [0, 36, 20, "circle", false, true, ""]);
  const lg = X.controllerLook({ space: 10, card: { avatar: { size: "lg", shape: "rectangle" }, showIndicator: true, showTooltip: false } });
  assert.deepEqual([lg.space, lg.size, lg.icon, lg.shape, lg.indicator, lg.tooltip], [10, 48, 24, "rectangle", true, false]);
  const own = X.controllerLook({ card: { avatar: { size: "custom", buttonSize: 30, iconSize: 40 } } });
  assert.deepEqual([own.size, own.icon], [30, 30], "an icon no larger than its button");
  assert.deepEqual([X.controllerLook({ card: { avatar: { size: "custom", buttonSize: null } } }).size, X.controllerLook({ card: { avatar: { size: "custom", buttonSize: 4 } } }).size], [36, 24]);
  const v = X.controllerLook({ advanced: true, card: { variant: {
    default: { bg: "#ffffff", color: "#080808", iconColor: "#000000", bold: true, border: { color: "#076fe5", width: "1px" }, boxShadow: { offsetX: "1px", offsetY: "1px", blur: "2px", spread: "0px", color: "#000000" } },
    active: { bg: "#005eca", color: "#ffffff", iconColor: "#ffffff" }, hover: { bg: "var(--primary-600)", iconColor: "red;x" } } } }).variant;
  assert.equal(v.item.default, "color:#080808;background:#ffffff;font-weight:700;border:1px solid #076fe5;box-shadow:1px 1px 2px 0px #000000");
  assert.deepEqual([v.item.active, v.icon.active, v.item.hover, v.icon.hover], ["color:#ffffff;background:#005eca", "color:#ffffff", "background:var(--primary-600)", ""]);
  assert.equal(X.controllerLook({ advanced: false, card: { variant: { default: { bg: "#000" } } } }).variant.item.default, "", "its variant only where advanced is on");
  assert.equal(X.controllerLook(null).size, 36);
});

test("a scrolling page's screen group (§5.35 step 70)", () => {
  const g = X.screenGroupLook({ screens: ["s1", 3, "s2"], label: "Story", triggerType: "UPPER", transitionType: "COVER", panelTransitionType: "FADE", stretchPanel: true, verticalSpace: "20%" });
  assert.deepEqual([g.screens, g.label, g.trigger, g.main, g.panel, g.stretch, g.space], [["s1", "s2"], "Story", 0.25, "cover", "fade", true, { share: 0.2 }]);
  const d = X.screenGroupLook({ triggerType: "x", transitionType: "SLIDE", verticalSpace: "0" });
  assert.deepEqual([d.trigger, d.main, d.panel, d.stretch, d.space], [0.5, "fade", "push", false, { px: 0 }]);
  assert.deepEqual([X.screenGroupLook({ triggerType: "TOP" }).trigger, X.screenGroupLook({ triggerType: "BOTTOM" }).trigger, X.screenGroupLook({ verticalSpace: "250%" }).space], [0, 1, { share: 1 }]);
  const p = X.screenPanel({ panel: { side: "right", size: "20%", offset: "50px", overlay: true, layout: { LARGE: "l1" }, padding: { number: [20], unit: "px" }, gap: 10, textColor: "#fff", background: { color: "#000", fillType: "fit", image: { url: "u" } } } });
  assert.deepEqual([p.side, p.size, p.offset, p.overlay, p.padding, p.gap], ["right", "20%", "50px", true, "20px 20px 20px 20px", "10px"]);
  assert.deepEqual(p.look, { backgroundColor: "#000", backgroundIMage: { url: "u" }, backgroundPosition: "fit", textColor: "#fff" });
  const c = X.screenPanel({ panel: { side: "center", size: null, offset: "nullpx", layout: {} } });
  assert.deepEqual([c.side, c.size, c.offset, c.overlay, c.gap], ["center", "30%", "0px", false, null]);
  assert.equal(X.screenPanel({ main: {} }), null, "a screen with no panel");
  assert.equal(X.screenPanel({ panel: { side: "left" } }), null, "nor one with no layout");
  assert.equal(X.screenPanel({ panel: { side: "left", offset: "-5px", layout: {} } }).offset, "0px");
});

test("a Text widget's dynamic content (§5.35 step 74)", () => {
  const enc = o => encodeURIComponent(JSON.stringify(o));
  const field = { type: "FIELD", exp: "{name}", jimuFieldName: "name", dataSourceId: "ds_1-0" };
  const html = `<p>Hi <exp data-uniqueid="u1" data-dsid="ds_1-0-dataView_1" data-expression="${enc({ name: "No name", parts: [field] })}">x<span>{name}</span></exp> and <exp data-dsid="ds_1-0" data-expression="${enc({ name: "Total", parts: [{ type: "FUNCTION", exp: "SUM" }, { type: "OPERATOR", exp: "(" }, { type: "FIELD", exp: "{pop}", jimuFieldName: "pop" }, { type: "OPERATOR", exp: ")" }], numberFormat: { useGrouping: true, maximumFractionDigits: 0 } })}"></exp>.</p>`;
  const r = X.textExpressions(html);
  assert.equal(r.html, "<p>Hi \u2063xbexp0\u2063 and \u2063xbexp1\u2063.</p>");
  assert.deepEqual(r.items.map(i => [i.dsid, i.name]), [["ds_1-0-dataView_1", "No name"], ["ds_1-0", "Total"]]);
  assert.equal(X.textExpressions(`<exp data-expression="${enc({ name: "n", parts: [field] })}"></exp>`).items[0].dsid, "ds_1-0", "no dsid: its field's");
  assert.equal(X.textExpressions(`<exp data-dsid="a" data-expression="not json"></exp>!`).html, "!");
  // Needs and values.
  const sum = r.items[1].parts;
  assert.deepEqual(X.expressionNeeds(sum), { record: false, stats: [{ key: "sum|pop|", type: "sum", field: "pop", arg: null }] });
  assert.equal(X.expressionValue(sum, null, { "sum|pop|": 1234.6 }), 1234.6);
  assert.equal(X.expressionNumber(1234.6, r.items[1].format, "en-US"), "1,235");
  assert.equal(X.expressionValue([field], { NAME: "Ada" }, {}), "Ada", "a field matched without case");
  assert.equal(X.expressionValue([field], null, {}), null, "no record, no value");
  const pct = [{ type: "FUNCTION", exp: "PERCENTILE_CONTINUOUS" }, { type: "OPERATOR", exp: "(" }, { type: "FIELD", exp: "{v}" }, { type: "OPERATOR", exp: "," }, { type: "NUMBER", exp: "50" }, { type: "OPERATOR", exp: ")" }];
  assert.deepEqual(X.expressionNeeds(pct).stats[0], { key: "percentile_cont|v|50", type: "percentile_cont", field: "v", arg: 50 });
  const ratio = [{ type: "OPERATOR", exp: "(" }, { type: "FIELD", exp: "{a}" }, { type: "OPERATOR", exp: "\u00a0" }, { type: "OPERATOR", exp: "+" }, { type: "NUMBER", exp: "2" }, { type: "OPERATOR", exp: ")" }, { type: "OPERATOR", exp: "*" }, { type: "OPERATOR", exp: "-" }, { type: "NUMBER", exp: "3" }];
  assert.equal(X.expressionValue(ratio, { a: 4 }, {}), -18);
  assert.equal(X.expressionValue([{ type: "FIELD", exp: "{a}" }, { type: "OPERATOR", exp: "/" }, { type: "NUMBER", exp: "0" }], { a: 4 }, {}), null, "a division by nought has no value");
  const joined = [{ type: "STRING", exp: '"Contact - "' }, { type: "OPERATOR", exp: "+" }, { type: "FIELD", exp: "{name}" }];
  assert.equal(X.expressionValue(joined, { name: "Ada" }, {}), "Contact - Ada");
  assert.equal(X.expressionValue(joined, {}, {}), null, "text joined to nothing is no value");
  const count = [{ type: "FUNCTION", exp: "COUNT" }, { type: "OPERATOR", exp: "(" }, { type: "OPERATOR", exp: ")" }];
  assert.deepEqual(X.expressionNeeds(count).stats, [{ key: "count||", type: "count", field: "", arg: null }]);
  assert.equal(X.expressionValue([{ type: "OPERATOR", exp: "%" }], {}, {}), null);
  // Views.
  const model = { dataSources: { ds_1: { type: "FEATURE_SERVICE", childDataSourceJsons: { 0: { dataViews: { dataView_1: { id: "dataView_1", where: { sql: "STATUS = 'Open'" }, orderBy: [{ jimuFieldName: "NAME", order: "DESC" }, { jimuFieldName: "x;drop" }] } } } } } } };
  assert.deepEqual(X.dataViewOf(model, "ds_1-0-dataView_1"), { main: "ds_1-0", selection: false, where: "STATUS = 'Open'", orderBy: ["NAME DESC"], label: "" });
  assert.deepEqual(X.dataViewOf(model, "ds_1-0-selection"), { main: "ds_1-0", selection: true, where: "", orderBy: [] });
  assert.deepEqual(X.dataViewOf(model, "ds_1-0"), { main: "ds_1-0", selection: false, where: "", orderBy: [] });
});

test("the records a page's address selects, as Portal's data_s writes them (§5.35 step 76)", () => {
  const got = X.urlSelections("#page=p1&data_s=id:widget_1-dataSource_1-abc-layer-2:1+2+x,where:dataSource_1-abc-layer-2:a%3E1%20AND%20b%3D'c%2Cd',"
    + "geometry:dataSource_1-abc-layer-2:" + encodeURIComponent(JSON.stringify({ xmin: 1, ymin: 2, xmax: 3, ymax: 4 })) + ",geometry:ds:{bad,id:ds:");
  assert.deepEqual(got.map(x => x.type), ["id", "where", "geometry"]);
  assert.deepEqual(got[0], { type: "id", ds: "widget_1-dataSource_1-abc-layer-2", ids: [1, 2] });
  assert.equal(got[1].where, "a>1 AND b='c,d'");
  assert.equal(got[2].geometryType, "esriGeometryEnvelope");
  assert.deepEqual(X.urlSelections("#page=p1"), []);
  assert.deepEqual(X.urlSelections("#data_s=%E0%A4%A"), []);
  const model = { dataSources: { dataSource_1: { id: "dataSource_1", type: "WEB_MAP", itemId: "m1" } }, widgets: {} };
  assert.deepEqual(X.urlSelectionUse(model, "widget_1-dataSource_1-abc-layer-2"), { dataSourceId: "dataSource_1-abc-layer-2", mainDataSourceId: "dataSource_1-abc-layer-2" });
  assert.equal(X.urlSelectionUse(model, "dataSource_9-x"), null);
  assert.equal(X.nearMeOptions({ config: { generalSettings: { urlParametersEnabled: true } } }, "").fromUrl, true);
  assert.equal(X.nearMeOptions({ config: {} }, "").fromUrl, false);
});

test("a card's second face arrives one by one only for FADE_IN and FLOAT_IN, at its pace (step 78)", () => {
  const one = (type, configType) => X.cardOneByOne({ transitionInfo: { oneByOneEffect: { type, option: { configType } } } });
  assert.deepEqual(one("FLOAT_IN", "SLOW"), { type: "float", ms: 900 });
  assert.deepEqual(one("FADE_IN", "GENTLE"), { type: "fade", ms: 600 });
  assert.deepEqual(one("FADE_IN"), { type: "fade", ms: 450 });
  assert.equal(one("NONE", "SLOW"), null);
  assert.equal(X.cardOneByOne({ transitionInfo: { oneByOneEffect: null } }), null);
  assert.equal(X.cardOneByOne({}), null);
});

test("an address's selection on a Query's output is named as that output (step 78)", () => {
  const model = { widgets: { q: { uri: "widgets/arcgis/query/", config: { queryItems: [{ configId: "1", useDataSource: { dataSourceId: "ds_1-0", mainDataSourceId: "ds_1-0" }, outputDataSourceId: "widget_q_output_1" }] } } }, dataSources: {} };
  assert.equal(X.urlSelectionOutput(model, "widget_q_output_1"), "widget_q_output_1");
  assert.equal(X.urlSelectionOutput(model, "widget_7-widget_q_output_1"), "widget_q_output_1");
  assert.equal(X.urlSelectionOutput(model, "ds_1-0"), "");
});

test("a List's row as its Text widgets write it (§5.35 step 79)", () => {
  const exp = (parts, name) => `<exp data-dsid="ds-1" data-expression="${encodeURIComponent(JSON.stringify({ name, parts }))}">x</exp>`;
  const fld = (f, rep = true) => ({ type: "FIELD", exp: `{${f}}`, dataSourceId: "ds-1", jimuFieldName: f, ...(rep ? { isFromRepeatedDataSourceContext: true } : {}) });
  const model = {
    layouts: { tl: { type: "FIXED", order: ["a", "b", "c"], content: {
      a: { type: "WIDGET", widgetId: "t2", bbox: { top: "50%", left: "0%" } },
      b: { type: "WIDGET", widgetId: "t1", bbox: { top: "0%", left: "0%" } },
      c: { type: "WIDGET", widgetId: "img", bbox: { top: "10%", left: "0%" } } } } },
    widgets: {
      t1: { uri: "widgets/common/text/", config: { text: `<p>Tree: ${exp([fld("tree")], "{Tree}")}</p>` } },
      t2: { uri: "widgets/common/text/", config: { text: `<p>${exp([fld("height"), { type: "OPERATOR", exp: "*" }, { type: "NUMBER", exp: "2" }, { type: "OPERATOR", exp: "+" }, { type: "STRING", exp: "\" m\"" }], "{Twice}")}`
        + ` ${exp([{ type: "FUNCTION", exp: "COUNT" }, { type: "OPERATOR", exp: "(" }, fld("tree"), { type: "OPERATOR", exp: ")" }], "{Count}")}`
        + ` ${exp([fld("tree", false)], "{Other}")}</p>` } },
      img: { uri: "widgets/common/image/", config: {} } } };
  const got = X.listRowTemplate(model, { layouts: { DEFAULT: { LARGE: "tl" } } });
  assert.equal(got.text, "<div><p>Tree: {tree}</p></div><div><p>{expression/xb0} Count Other</p></div>");
  assert.equal(got.script, 'return { attributes: { xb0: $datapoint.height * 2 + " m" } };');
  assert.equal(X.listRowTemplate(model, { layouts: { DEFAULT: { LARGE: "none" } } }), null);
  assert.equal(X.listRowTemplate({ layouts: { e: { content: {} } }, widgets: {} }, { layouts: { DEFAULT: { LARGE: "e" } } }), null);
});

test("a List's card with its pictures and buttons, in bands (§5.35 step 104)", () => {
  const fld = f => ({ type: "FIELD", exp: `{${f}}`, dataSourceId: "ds-1", jimuFieldName: f, isFromRepeatedDataSourceContext: true });
  const exp = (parts, name) => `<exp data-dsid="ds-1" data-expression="${encodeURIComponent(JSON.stringify({ name, parts }))}">x</exp>`;
  const model = {
    pages: { p1: { id: "p1" }, p2: { id: "p2", type: "LINK", linkUrl: "https://example.org/x", openTarget: "_blank" } }, pageTree: [{ id: "p1", under: [] }], home: "p1",
    dialogs: { d1: {} }, views: {}, sections: {},
    layouts: { card: { type: "FIXED", content: {
      img: { type: "WIDGET", widgetId: "img", bbox: { left: "0%", top: "0%", width: "30%", height: "100px" } },
      txt: { type: "WIDGET", widgetId: "txt", bbox: { left: "34%", top: "9%", width: "200px", height: "16%" } },
      b1: { type: "WIDGET", widgetId: "b1", bbox: { left: "34%", top: "80%", width: "60px", height: "24px" } },
      b2: { type: "WIDGET", widgetId: "b2", bbox: { left: "60%", top: "80%", width: "60px", height: "24px" } },
      sym: { type: "WIDGET", widgetId: "sym", bbox: { left: "90%", top: "80%", width: "20px", height: "20px" } } } } },
    widgets: {
      img: { uri: "widgets/common/image/", config: { functionConfig: { imgSourceType: "BYDYNAMICURL", dynamicUrlType: null, srcExpression: { name: "{URL}", parts: [fld("URL")] },
        altTextExpression: { name: "{Name}", parts: [fld("Name")] }, imageParam: { cropParam: { cropShape: "circle" } }, linkParam: { linkType: "DIALOG", value: "d1" } } } },
      txt: { uri: "widgets/common/text/", config: { text: `<p>${exp([fld("Name")], "{Name}")}</p>` } },
      b1: { uri: "widgets/common/button/", config: { functionConfig: { textExpression: { name: "Go", parts: [{ type: "STRING", exp: "\"Go\"" }] },
        linkParam: { linkType: "WEB_ADDRESS", openType: "_blank", expression: { name: "{Site}", parts: [fld("Site")] } } },
        styleConfig: { customStyle: { regular: { background: { color: "#012a84" }, text: { color: "#ffffff", bold: true, size: "18px" }, border: { type: "solid", color: "#000000", width: "2px" }, borderRadius: { number: [5, 5, 5, 5] } } } } } },
      b2: { uri: "widgets/common/button/", label: "More", config: { functionConfig: { text: "", linkParam: { linkType: "PAGE", value: "p2" } } } },
      sym: { uri: "widgets/common/image/", config: { functionConfig: { imgSourceType: "BYDYNAMICURL", dynamicUrlType: "SYMBOL", symbolScale: 0.6 } } } } };
  const list = { layouts: { DEFAULT: { LARGE: "card" } }, config: { cardConfigs: { DEFAULT: { cardSize: { LARGE: { width: 400, height: 200 } } } } } };
  const got = X.listRowTemplate(model, list);
  assert.equal(got.text, "<div><p>{Name}</p></div>", "the text-only template is still written");
  const L = got.layout;
  assert.deepEqual(L.card, { width: 400, height: 200 });
  assert.equal(L.bands.length, 2, "the picture and the text share a band; the buttons below them make a second");
  assert.deepEqual(L.bands[0].map(x => x.kind), ["image", "text"]);
  assert.deepEqual(L.bands[1].map(x => x.kind), ["button", "button", "image"]);
  const [pic, txt] = L.bands[0];
  assert.deepEqual(pic.src, { type: "url", template: "{URL}" });
  assert.equal(pic.alt, "{Name}");
  assert.equal(pic.round, true);
  assert.deepEqual(pic.link, { dialog: "d1" });
  assert.equal(pic.width, 30);
  assert.equal(pic.height, 100);
  assert.equal(txt.width, 50, "200 px of a 400 px card");
  assert.equal(txt.gap, 4, "from the picture's right edge at 30% to the text at 34%");
  const [b1, b2, sym] = L.bands[1];
  assert.equal(b1.text, "Go");
  assert.deepEqual(b1.link, { href: "{Site}", target: "_blank" });
  assert.deepEqual(b1.look, { background: "#012a84", color: "#ffffff", bold: true, size: 18, border: { color: "#000000", width: 2, type: "solid" }, radius: 5 });
  assert.equal(b2.text, "More", "a button with no text is named by its label");
  assert.deepEqual(b2.link, { href: "https://example.org/x", target: "_blank" });
  assert.deepEqual(sym.src, { type: "symbol", scale: 0.6 });
  assert.deepEqual(X.rowImageSource({ imgSourceType: "BYDYNAMICURL", dynamicUrlType: "ATTACHMENT" }, () => ""), { type: "attachment" });
  assert.deepEqual(X.rowImageSource({ imgSourceType: "", imageParam: { url: "${appResourceUrl}/images/a.png" } }, () => ""), { type: "static", url: "${appResourceUrl}/images/a.png" });
  assert.equal(X.rowImageSource({ imgSourceType: "BYDYNAMICURL", srcExpression: null }, () => ""), null);
  assert.equal(X.rowLink(model, { linkType: "PAGE", value: "p1" }, () => "").href, "#page=p1");
  assert.equal(X.rowLink(model, { linkType: "DIALOG", value: "nope" }, () => ""), null);
  assert.equal(X.rowLink(model, { linkType: "BLOCK", value: "x" }, () => ""), null);
  const pct = X.listRowTemplate(model, { ...list, config: { cardConfigs: { DEFAULT: { cardSize: { LARGE: { width: "25%", height: "300px" } } } } } });
  assert.deepEqual(pct.layout.card, { width: 360, height: 300 }, "a card sized in percent is read as 360 wide (INFERRED (jjjjjjjj))");
  assert.equal(X.listRowTemplate({ layouts: { e: { content: { a: { type: "WIDGET", widgetId: "t", bbox: {} } } } }, widgets: { t: { uri: "widgets/common/text/", config: { text: "<p>x</p>" } } } },
    { layouts: { DEFAULT: { LARGE: "e" } } }).layout, undefined, "a card of texts alone keeps the text template");
});

test("an Arcade part is its script's answer where the page runs one, in a Text and in a List's row (step 79)", () => {
  const parts = [{ type: "ARCADE", exp: "return $feature.a + 1;" }];
  assert.equal(X.expressionValue(parts, { a: 1 }, {}), null);
  assert.equal(X.expressionValue(parts, { a: 1 }, {}, (s, r) => r.a + 1), 2);
  assert.equal(X.expressionValue(parts, null, {}, () => 2), null);
  assert.equal(X.expressionNeeds(parts).record, true);
  const exp = `<exp data-expression="${encodeURIComponent(JSON.stringify({ name: "{Full}", parts: [{ type: "ARCADE", exp: "return $feature.x;", isFromRepeatedDataSourceContext: true }] }))}">x</exp>`;
  const model = { layouts: { l: { content: { a: { type: "WIDGET", widgetId: "t", bbox: {} } } } }, widgets: { t: { uri: "widgets/common/text/", config: { text: `<p>${exp}</p>` } } } };
  const got = X.listRowTemplate(model, { layouts: { DEFAULT: { LARGE: "l" } } });
  assert.equal(got.text, "<div><p>{expression/xba0}</p></div>");
  assert.deepEqual(got.rows, { xba0: "return $feature.x;" });
  assert.equal(got.script, null);
});

test("a Search's own sources, hint and counts (§5.35 step 81)", () => {
  const o = X.searchOptions({ config: { hint: "Find a place", maxSuggestions: 4, resultMaxNumber: 30, isShowRecentSearches: true, recentSearchesMaxNumber: 3,
    isAutoSelectFirstResult: true, isUseCurrentLoation: true, datasourceConfig: [
      { searchServiceType: "GeocodeService", label: "World", hint: "Address or place", countryCode: "tr,de", isSupportSuggest: true },
      { searchServiceType: "GeocodeService", label: "Second geocoder" },
      { searchServiceType: "FeatureService", label: "Stations", hint: "A station's name", useDataSource: { dataSourceId: "ds" },
        searchFields: [{ name: "NAME", type: "STRING" }, { name: "bad name;", type: "STRING" }], displayFields: [{ name: "NAME", type: "STRING" }] },
      { searchServiceType: "FeatureService", label: "No fields", useDataSource: { dataSourceId: "ds" }, searchFields: [] }] } });
  assert.deepEqual(o.sources.map(s => [s.kind, s.label, s.hint]), [["geocoder", "World", "Address or place"], ["layer", "Stations", "A station's name"]], "one geocoder; a layer needs a field");
  assert.equal(o.sources[0].countryCode, "TR,DE");
  assert.deepEqual(o.sources[1].fields.map(f => f.name), ["NAME"], "a field that is not a column name is left out");
  assert.deepEqual([o.hint, o.suggestions, o.results, o.recent, o.autoSelect, o.myLocation], ["Find a place", 4, 20, 3, true, true]);
  assert.deepEqual(X.searchOptions({ config: {} }), { sources: [], hint: "", suggestions: 6, results: 6, recent: 0, autoSelect: false, myLocation: false, filtering: false });
  assert.equal(X.searchOptions({ config: { enableFiltering: true } }).filtering, true);
  // A Search that filters, and one with no map, give each layer they search a filter source (step 86).
  const sm = { widgets: {
    s1: { uri: "widgets/common/search/", useMapWidgetIds: [], config: { datasourceConfig: [{ searchServiceType: "FeatureService", useDataSource: { dataSourceId: "ds1" }, searchFields: [{ name: "NAME", type: "STRING" }] }] } },
  }, dataSources: {} };
  assert.equal(X.searchFilterId("s1", { dataSourceId: "ds1" }), "xbs:s1:ds1");
  // Step 87: a map's viewpoint, layer visibility and active source; a Filter's filters; a Search's status; print preview; a block.
  const e = o => encodeURIComponent(JSON.stringify(o));
  const u87 = X.urlParameters("?print_preview=1&block_id=layout_0_3",
    `#m=viewpoint:${e({ rotation: 10, scale: 5000, targetGeometry: { x: 1, y: 2, spatialReference: { wkid: 3857 } } })},layer_visibility:${e({ d: { "d-L1": false, "d-L2": "no" } })},active_datasource_id:dataSource_4`
    + `&f=filters:${e([{ name: "A", clauses: [{ index: 0, values: 3 }] }, { clauses: [] }])}&s=search_status:${e({ enabledList: ["c1", "bad id"] })}`);
  const vp87 = { rotation: 10, scale: 5000, targetGeometry: { x: 1, y: 2, spatialReference: { wkid: 3857 } } };
  assert.deepEqual(u87.widgets.m, { viewpoint: { center: { x: 1, y: 2, wkid: 3857 }, scale: 5000, rotation: 10 }, sceneViewpoint: vp87, layerVisibility: { d: { "d-L1": false } }, activeDataSource: "dataSource_4" });
  // Step 90: a camera alone is a scene's viewpoint, which a web map has no use for.
  const cam90 = { camera: { position: { x: 5, y: 6, z: 700, spatialReference: { wkid: 102100 } }, heading: 20, tilt: 50 } };
  assert.deepEqual(X.urlParameters("", `#m=viewpoint:${e(cam90)}`).widgets.m, { sceneViewpoint: cam90 });
  assert.deepEqual(u87.widgets.f, { filters: [{ name: "A", clauses: [{ index: 0, values: [3] }] }] });
  assert.deepEqual(u87.widgets.s, { searchStatus: { sources: ["c1"] } });
  assert.equal(u87.printPreview, true);
  assert.equal(u87.block, "layout_0_3");
  assert.equal(X.urlParameters("?block_id=a b", "").block, "");
  assert.ok(X.toDashboard(sm).panels.get("s1"), "a Search with no map is still drawn");
  assert.equal(X.toDashboard(sm).panels.get("s1").mapId, null);
  assert.equal(X.searchOptions({ config: { datasourceConfig: [{ searchServiceType: "GeocodeService", countryCode: "x'); drop" }] } }).sources[0].countryCode, "");
});

test("Portal's address parameters, each checked against what it is for (§5.35 step 82)", () => {
  const u = X.urlParameters("?views=View-2,v3&dlg=Window-1&disable_window_focus=true&data_filter=ds1:objectid%3D1,ds2:name%20IN%20('a','b')&zoom_to_selection=true",
    "#page=p1&widget_2=center:-10373125.39%2C4598516.55%2C102100,level:12,rotation:45&map_9=scale:19257701,marker:120%2C40%3B%3BTitle%3BLabel&search_1=text:K%C4%B1z%C4%B1lay&bad=center:x%2Cy");
  assert.deepEqual(u.views, ["View-2", "v3"]);
  assert.equal(u.dialog, "Window-1");
  assert.equal(u.dialogFocus, false);
  assert.deepEqual(u.filters, [{ ds: "ds1", where: "objectid=1" }, { ds: "ds2", where: "name IN ('a','b')" }], "a where clause keeps its own commas");
  assert.equal(u.zoomToSelection, true);
  assert.deepEqual(u.widgets.widget_2, { center: { x: -10373125.39, y: 4598516.55, wkid: 102100 }, level: 12, rotation: 45 });
  assert.deepEqual(u.widgets.map_9, { scale: 19257701, marker: { x: 120, y: 40, wkid: 4326, title: "Title", label: "Label" } });
  assert.deepEqual(u.widgets.search_1, { text: "Kızılay" });
  assert.equal(u.widgets.bad, undefined, "a centre that is not numbers is left out");
  assert.equal(u.widgets.page, undefined, "Studio's own page= is not a widget");
  assert.equal(X.urlParameters("", "#data_s=id:ds:1&zoom_to_selection=false").zoomToSelection, false);
  assert.deepEqual(X.urlParameters("?views=<script>&dlg=a%20b", "").views, []);
  assert.equal(X.urlParameters("?dlg=a%20b", "").dialog, "");
});

test("a map widget's web scene is the first source it names, and then it has no web map (step 83)", () => {
  const model = { dataSources: { m: { id: "m", type: "WEB_MAP", itemId: "map1" }, s: { id: "s", type: "WEB_SCENE", itemId: "scene1" } } };
  const w = (first, ...uses) => ({ config: first ? { initialMapDataSourceID: first } : {}, useDataSources: uses.map(id => ({ dataSourceId: id })) });
  assert.equal(X.webSceneOf(model, w(null, "s")), "scene1");
  assert.equal(X.webMapOf(model, w(null, "s")), null);
  assert.equal(X.webSceneOf(model, w("s", "m", "s")), "scene1", "initialMapDataSourceID comes first");
  assert.equal(X.webMapOf(model, w("s", "m", "s")), null);
  assert.equal(X.webSceneOf(model, w(null, "m", "s")), null, "a web map named first is drawn");
  assert.equal(X.webMapOf(model, w(null, "m", "s")), "map1");
  assert.equal(X.webSceneOf(model, w(null)), null);
});

test("a 3D Toolbox's tools and a Fly Controller's ways (step 84)", () => {
  const tb = X.toolboxOptions({ config: { arrangement: { style: "icon", direction: "vertical" }, tools: [
    { id: "daylight", enable: true, config: { playSpeedMultiplier: "2.0", dateOrSeason: "season", timezone: false } },
    { id: "weather", enable: false }, { id: "measure", enable: true }, { id: "slice", enable: true, activedOnLoad: true, config: { excludeGroundSurface: true } },
    { id: "shadowcast", enable: true, config: { visType: "nonsense" } }] } });
  assert.deepEqual(tb.tools.map(t => t.id), ["daylight", "slice", "shadowcast"], "disabled and unknown tools are passed over");
  assert.equal(tb.icons, true);
  assert.equal(tb.vertical, true);
  assert.deepEqual([tb.tools[0].speed, tb.tools[0].season, tb.tools[0].timezone, tb.tools[0].datePicker], [2, true, false, true]);
  assert.deepEqual([tb.tools[1].open, tb.tools[1].ground], [true, false]);
  assert.equal(tb.tools[2].visualization, "threshold");
  // Step 94: Daylight's steps, autoplay, season and today; the weather's own values; Shadow Cast's today; Slice's slices.
  assert.deepEqual([tb.tools[0].steps, tb.tools[0].autoplay, tb.tools[0].currentSeason, tb.tools[0].now], [5, false, null, false]);
  assert.equal(tb.tools[2].now, false);
  const tb2 = X.toolboxOptions({ config: { tools: [
    { id: "daylight", config: { timeSliderSteps: 15, dateTimeAutoPlay: true, currentSeason: "winter", defaultTimeSettingMode: "syncWithCurrentDateAndTime" } },
    { id: "weather", config: { weatherType: "rainy", rainyConfig: { cloudCover: 0.8, precipitation: 1.7 }, foggyConfig: { fogStrength: "0.2" }, sunnyConfig: {} } },
    { id: "shadowcast", config: { defaultTimePeriodSettingMode: "syncWithCurrentDateAndTime" } },
    { id: "slice", config: { analyses: [{ shape: { type: "plane" } }, "x"] } }] } });
  assert.deepEqual([tb2.tools[0].steps, tb2.tools[0].autoplay, tb2.tools[0].currentSeason, tb2.tools[0].now], [15, true, "winter", true]);
  assert.deepEqual(tb2.tools[1].values, { rainy: { cloudCover: 0.8, precipitation: 1 }, foggy: { fogStrength: 0.2 } });
  assert.equal(tb2.tools[2].now, true);
  assert.equal(tb2.tools[3].analyses.length, 1);
  assert.deepEqual(X.toolboxOptions({}).tools.map(t => t.id), X.TOOLBOX_TOOLS, "a toolbox with no list has every tool");
  const fly = X.flyOptions({ config: { layout: "PALETTE", itemsList: [{ name: "ROTATE", isInUse: true, direction: "CW", defaultSpeed: "slow", rotationPauseTime: "2.5" },
    { name: "PATH", isInUse: false }, { name: "ROUTE", isInUse: true }] } });
  assert.deepEqual(fly.ways, [{ name: "ROTATE", speed: 0.5, clockwise: true, pause: 2.5 }]);
  assert.equal(fly.vertical, false);
  assert.deepEqual(X.flyOptions({}).ways.map(w => w.name), ["ROTATE", "PATH"]);
});
