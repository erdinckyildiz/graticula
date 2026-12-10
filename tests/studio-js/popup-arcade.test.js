// A web map pop-up's Arcade expressions (D-552): popupInfo.expressionInfos named as {expression/name} in a title or a
// description and as `expression/name` field infos, evaluated with the pop-up profile ($feature, $layer, $map,
// $datastore, $userInput, $view) — developers.arcgis.com/arcade/profiles/popup/ and
// developers.arcgis.com/web-map-specification/objects/popupExpressionInfo/.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const W = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const A = require(path.join(W, "arcade.js"));
const FS = require(path.join(W, "arcade-featureset.js"));
const PA = require(path.join(W, "popup-arcade.js"));

const SR = { wkid: 102100, latestWkid: 3857 };
const square = (x, y, size) => ({ rings: [[[x, y], [x, y + size], [x + size, y + size], [x + size, y], [x, y]]], spatialReference: SR });
const fields = [
  { name: "objectid", type: "esriFieldTypeOID" },
  { name: "name", type: "esriFieldTypeString" },
  { name: "pop", type: "esriFieldTypeInteger" },
  { name: "area_km2", type: "esriFieldTypeDouble" },
  { name: "surveyed", type: "esriFieldTypeDate" },
];
const layer = { objectIdField: "objectid", geometryType: "esriGeometryPolygon" };
const attributes = { objectid: 7, name: "Ada", pop: 1200, area_km2: 4, surveyed: Date.UTC(2026, 0, 2) };

const popup = (expressionInfos, more = {}) => ({ title: "{name}", fieldInfos: [], expressionInfos, ...more });

test("only the expressions a pop-up names are evaluated, by name without regard to case", () => {
  const info = popup([
    { name: "density", title: "People per km²", expression: "Round($feature.pop / $feature.area_km2, 1)", returnType: "number" },
    { name: "unused", expression: "1/0 + Foo()" },
    { name: "Label", expression: "Upper($feature.name) + ' (' + Year($feature.surveyed) + ')'", returnType: "string" },
  ], { title: "{expression/LABEL}", fieldInfos: [{ fieldName: "expression/density", label: "Density", visible: true }] });
  const compiled = PA.compile(info);
  assert.deepEqual([...compiled.referenced].sort(), ["density", "label"]);
  const result = PA.evaluate(compiled, { attributes, fields, layer, zone: "UTC" });
  assert.equal(result.values.get("density"), 300);
  assert.equal(result.values.get("label"), "ADA (2026)");
  assert.equal(result.errors.size, 0);
  assert.equal(result.values.has("unused"), false);
});

test("a description replaces the field list, so its field infos' expressions are not evaluated then", () => {
  const info = popup([{ name: "a", expression: "1" }, { name: "b", expression: "2" }],
    { description: "Value {expression/a}", fieldInfos: [{ fieldName: "expression/b", visible: true }] });
  assert.deepEqual([...PA.compile(info).referenced], ["a"]);
  // A hidden field info is not evaluated either.
  const hidden = popup([{ name: "b", expression: "2" }], { fieldInfos: [{ fieldName: "expression/b", visible: false }] });
  assert.equal(PA.compile(hidden).referenced.has("b"), false);
});

test("a failing, missing or malformed expression is an error beside its name, and the others still answer", () => {
  const info = popup([
    { name: "ok", expression: "$feature.pop * 2" },
    { name: "bad", expression: "var x = ;" },
    { name: "throws", expression: "$feature.nosuchfield" },
  ], { description: "{expression/ok} {expression/bad} {expression/throws} {expression/absent}" });
  const result = PA.evaluate(PA.compile(info), { attributes, fields, layer });
  assert.equal(result.values.get("ok"), 2400);
  assert.ok(result.errors.get("bad").message.length > 0);
  assert.ok(result.errors.get("throws").message.length > 0);
  assert.match(result.errors.get("absent").message, /no expression named 'absent'/);
});

test("the feature's geometry is measured, and $userInput and $view are the click and the map", () => {
  const info = popup([
    { name: "ha", expression: "Round(Area($feature, 'hectares'), 2)", returnType: "number" },
    { name: "inside", expression: "IIf(Contains($feature, $userInput), 'clicked inside', 'clicked outside')" },
    { name: "scale", expression: "Text($view.scale, '#,###')" },
    { name: "since", expression: "IIf(IsEmpty($view.timeProperties.currentStart), 'no time', Year($view.timeProperties.currentStart))" },
  ], { description: "{expression/ha} {expression/inside} {expression/scale} {expression/since}" });
  const result = PA.evaluate(PA.compile(info), {
    attributes, fields, layer, geometry: square(0, 0, 1000), userInput: { x: 10, y: 10, spatialReference: SR }, scale: 25000, zone: "UTC",
  });
  assert.equal(result.values.get("ha"), 100);
  assert.equal(result.values.get("inside"), "clicked inside");
  assert.equal(result.values.get("scale"), "25,000");
  assert.equal(result.values.get("since"), "no time");
  const timed = PA.evaluate(PA.compile(info), { attributes, fields, layer, time: { start: Date.UTC(2020, 5, 1) }, zone: "UTC" });
  assert.equal(timed.values.get("since"), 2020);
});

test("$map, $layer and $datastore are lent: pending until fetched, then answered from what was fetched", () => {
  const info = popup([
    { name: "zip", expression: "var zips = Intersects(FeatureSetByName($map, 'ZIP codes', ['zip']), $feature); var z = First(zips); return IIf(IsEmpty(z), '', z.zip)" },
    { name: "peers", expression: "Count($layer)" },
    { name: "rivers", expression: "Count(FeatureSetByName($datastore, 'rivers', ['*'], false))" },
  ], { description: "{expression/zip} {expression/peers} {expression/rivers}" });
  const compiled = PA.compile(info);
  const kept = new Map();
  const source = request => kept.get(FS.formRequestKey(request)) || null;
  const context = { attributes, fields, layer, geometry: square(0, 0, 10), featureSets: source };

  const first = PA.evaluate(compiled, context);
  assert.deepEqual([...first.pending].sort(), ["peers", "rivers", "zip"]);
  assert.deepEqual(first.needed.map(r => r.kind).sort(), ["datastore", "layer", "map"]);
  assert.equal(first.errors.size, 0);
  const datastore = first.needed.find(r => r.kind === "datastore");
  assert.equal(datastore.title, "rivers");
  assert.equal(datastore.geometry, false);

  for (const request of first.needed) {
    if (request.kind === "map") {
      kept.set(FS.formRequestKey(request), { fields: [{ name: "zip", type: "esriFieldTypeString" }], geometryType: "esriGeometryPolygon",
        features: [{ attributes: { zip: "34000" }, geometry: square(-5, -5, 20) }, { attributes: { zip: "06000" }, geometry: square(500, 500, 20) }] });
    } else if (request.kind === "layer") {
      kept.set(FS.formRequestKey(request), { fields, features: [{ attributes }, { attributes: { ...attributes, objectid: 8 } }] });
    } else {
      kept.set(FS.formRequestKey(request), { error: "the service answered 403", title: "rivers" });
    }
  }
  const second = PA.evaluate(compiled, context);
  assert.equal(second.pending.size, 0);
  assert.equal(second.values.get("zip"), "34000");
  assert.equal(second.values.get("peers"), 2);
  assert.match(second.errors.get("rivers").message, /403/);
  assert.equal(second.errors.get("rivers").failedLayer, "rivers");
});

test("without a lender, $map, $layer and $datastore are refused by name, and $graph always", () => {
  const info = popup([
    { name: "m", expression: "Count($map)" },
    { name: "d", expression: "Count(FeatureSetByName($datastore, 'x'))" },
    { name: "g", expression: "$graph" },
  ], { description: "{expression/m}{expression/d}{expression/g}" });
  const result = PA.evaluate(PA.compile(info), { attributes, fields, layer });
  assert.match(result.errors.get("m").message, /\$map/);
  assert.match(result.errors.get("d").message, /\$datastore/);
  assert.match(result.errors.get("g").message, /knowledge graph/);
});

test("display: null is empty, a number stays a number, a date and a Boolean are Arcade's text", () => {
  assert.equal(PA.display(null), null);
  assert.equal(PA.display(3.5), 3.5);
  assert.equal(PA.display(true), "true");
  assert.equal(PA.display("x"), "x");
  assert.equal(typeof PA.display(new A.ArcDate(Date.UTC(2026, 0, 2), A.zoneOf("UTC"))), "string");
  assert.equal(PA.expressionName(" Expression/Area "), "area");
  assert.equal(PA.expressionName("name"), null);
});

test("an engine error is worded for a pop-up's reader: not a form, not Field Maps, no line number", () => {
  assert.equal(PA.said("The Arcade function Union is not built in Studio's form engine: geometry operations are not built in Studio's form engine (ADR-313, D-476); Field Maps runs them. (line 1)"),
    "The Arcade function Union is not built in Studio's Arcade: geometry operations are not built in Studio's Arcade (ADR-313, D-476); ArcGIS's map viewer runs them.");
});

test("the reader's note names what an expression uses and where to see it, with no register ids", () => {
  assert.equal(PA.readerNote("The Arcade function Union is not built in Studio's form engine: geometry operations are not built in Studio's form engine (ADR-313, D-476); Field Maps runs them. (line 1)"),
    "uses Union, which Studio cannot calculate yet. Open the map in ArcGIS Map Viewer to see this value.");
  assert.equal(PA.readerNote("The profile variable '$graph' is not available in Studio's form engine: a knowledge graph is not served by this server."),
    "uses $graph, which Studio cannot calculate yet. Open the map in ArcGIS Map Viewer to see this value.");
  assert.match(PA.readerNote("The layer this expression reads could not be read: 403", "Rivers"), /^reads the layer 'Rivers', which could not be read/);
  assert.equal(PA.readerNote("The pop-up has no expression named 'x'."), "the pop-up names an expression the map does not hold.");
  const other = PA.readerNote("Expected an expression (ADR-313, D-476) (line 2)");
  assert.doesNotMatch(other, /ADR-|D-\d|line/);
});
