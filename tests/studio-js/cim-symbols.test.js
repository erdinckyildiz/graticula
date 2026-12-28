// ArcGIS's multilayer symbols: places along a line, what moves, and what the Style panel edits (ADR-373).
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const www = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const C = require(path.join(www, "cim-symbols.js"));

const straight = C.measure([[0, 0], [100, 0]]);
const at = placement => C.distances(placement, straight, 1).map(d => Math.round(d));

test("marks along a line stand a step apart, and both ends are alike when the placement asks for it", () => {
  assert.deepEqual(at({ type: "CIMMarkerPlacementAlongLineSameSize", placementTemplate: [25], endings: "NoConstraint" }), [0, 25, 50, 75, 100]);
  const half = at({ type: "CIMMarkerPlacementAlongLineSameSize", placementTemplate: [30], endings: "WithHalfGap" });
  assert.equal(half[0], 100 - half[half.length - 1], "the gap before the first mark is the gap after the last");
});

test("a step of nothing, or a line of no length, places nothing and never hangs", () => {
  assert.deepEqual(at({ type: "CIMMarkerPlacementAlongLineSameSize", placementTemplate: [0] }), []);
  assert.deepEqual(C.distances({}, C.measure([[5, 5], [5, 5]]), 1), []);
  assert.ok(at({ type: "CIMMarkerPlacementAlongLineSameSize", placementTemplate: [0.0001] }).length <= 401);
});

test("marks are put at the ends, at ratios, on vertices and in the middle", () => {
  assert.deepEqual(at({ type: "CIMMarkerPlacementAtExtremities", extremityPlacement: "JustBegin" }), [0]);
  assert.deepEqual(at({ type: "CIMMarkerPlacementAtExtremities" }), [0, 100]);
  assert.deepEqual(at({ type: "CIMMarkerPlacementAtRatioPositions", positionArray: [0.25, 0.5] }), [25, 50]);
  assert.deepEqual(at({ type: "CIMMarkerPlacementOnVertices" }), [0, 100]);
  assert.deepEqual(at({ type: "CIMMarkerPlacementOnLine" }), [50]);
});

test("a place on a line knows which way the line goes there", () => {
  const bend = C.measure([[0, 0], [10, 0], [10, 0], [10, 10]]);
  assert.deepEqual(C.placeAt(bend, 5), [5, 0, 0]);
  const [x, y, way] = C.placeAt(bend, 15);
  assert.deepEqual([x, y, Math.round(way * 180 / Math.PI)], [10, 5, 90]);
});

test("a mark that travels by speed goes on from the other end, and stands still when the map is stopped", () => {
  const part = C.marker("arrow", [1, 2, 3], 10, { markerPlacement: C.along(50), animations: [C.travel(20)] });
  assert.equal(C.travelled(part, straight, 3, 0, 1), 60);
  assert.deepEqual(C.moved([0, 50], 60, straight), [60, 10]);
  assert.equal(C.travelled(part, straight, null, 0, 1), 0);
});

test("an animation repeats, waits, turns back and ends as its document says", () => {
  const p = more => ({ duration: 2, easing: "Linear", ...more });
  assert.equal(C.phase(p({}), 1), 0.5);
  assert.equal(C.phase(p({}), 3), 0.5);
  assert.equal(C.phase(p({ repeatDelay: 2 }), 3), 1);
  assert.equal(C.phase(p({ repeatType: "Oscillate" }), 3), 0.5);
  assert.equal(C.phase(p({ repeatType: "None" }), 9), 1);
  assert.equal(C.phase(p({ startTimeOffset: 5 }), 1), 0);
  assert.equal(C.phase(p({ playAnimation: false }), 1), 0);
});

test("a tint colours every layer but the locked ones, and leaves the original alone", () => {
  const road = C.PRESETS.line.casing.make([10, 20, 30], 4);
  const red = C.tint(road, "#ff0000");
  assert.deepEqual(C.layersOf(red)[0].color, [255, 0, 0, 255]);
  assert.deepEqual(C.layersOf(red)[1].color, C.layersOf(road)[1].color);
  assert.deepEqual(C.layersOf(road)[0].color, [10, 20, 30, 255]);
});

test("a layer moves one place at a time and never off the list", () => {
  const road = C.PRESETS.line.casing.make([10, 20, 30], 4);
  assert.equal(C.reorder(road, 0, -1), false);
  assert.equal(C.reorder(road, 0, 1), true);
  assert.equal(C.layersOf(road)[1].width, 4);
});

test("a resized symbol keeps its proportions", () => {
  const road = C.resize(C.PRESETS.line.casing.make([10, 20, 30], 4), 12);
  assert.deepEqual(C.layersOf(road).map(l => l.width), [8, 12]);
});

test("the colour a symbol is known by is that of its first unlocked layer, whichever way the colour is written", () => {
  assert.deepEqual(C.colourOf(C.PRESETS.line.casing.make([10, 20, 30], 4)), [10, 20, 30, 1]);
  assert.deepEqual(C.colourOf(C.PRESETS.point.ringed.make([9, 8, 7], 8)), [9, 8, 7, 1]);
  assert.deepEqual(C.rgba({ type: "CIMRGBColor", values: [1, 2, 3, 50] }), [1, 2, 3, 0.5]);
  assert.deepEqual(C.rgba({ type: "CIMCMYKColor", values: [0, 100, 100, 0, 100] }), [255, 0, 0, 1]);
  assert.deepEqual(C.rgba({ type: "CIMHSVColor", values: [120, 100, 100, 100] }), [0, 255, 0, 1]);
});

test("every symbol to start from is one this module draws, and says when it moves", () => {
  class Style { constructor(o) { Object.assign(this, o); } setZIndex(z) { this.z = z; } }
  const ol = { style: { Style } };
  for (const [kind, presets] of Object.entries(C.PRESETS)) {
    for (const [name, one] of Object.entries(presets)) {
      const made = one.make([1, 2, 3], 6);
      assert.equal(C.styles(ol, made).length, C.layersOf(made).length, `${kind} ${name}`);
    }
  }
  assert.equal(C.moves(C.PRESETS.line.flow.make([1, 2, 3], 2)), true);
  assert.equal(C.moves(C.PRESETS.line.casing.make([1, 2, 3], 2)), false);
  const drawn = C.styles(ol, C.PRESETS.line.casing.make([1, 2, 3], 2), true);
  assert.deepEqual(drawn.map(s => s.z), [0, 1], "drawn across features, the lower layer of all comes first");
});

test("a symbol with nothing this module draws is left to the plain style, and one switched off draws nothing", () => {
  const ol = { style: { Style: class { constructor() {} } } };
  assert.equal(C.styles(ol, { type: "CIMSymbolReference", symbol: { type: "CIMLineSymbol", symbolLayers: [{ type: "CIMGradientStroke" }] } }), null);
  assert.deepEqual(C.styles(ol, { type: "CIMSymbolReference", symbol: { type: "CIMLineSymbol", symbolLayers: [{ ...C.stroke([1, 1, 1], 1), enable: false }] } }), []);
});

test("an arc of a curve ring passes through its middle point", () => {
  const ring = C.flat([[1, 0], { c: [[-1, 0], [0, 1]] }]);
  assert.ok(ring.some(p => Math.hypot(p[0], p[1] - 1) < 0.1));
  assert.ok(ring.every(p => Math.abs(Math.hypot(p[0], p[1]) - 1) < 1e-6));
});

test("a class's whole symbol takes the place of its simple one, and a renderer without any is the same object", () => {
  globalThis.GraticulaCim = C;
  const S = require(path.join(www, "esri-symbols.js"));
  const rich = C.PRESETS.line.casing.make([1, 2, 3], 2), flat = { type: "esriSLS", color: [1, 2, 3, 255], width: 2 };
  assert.equal(S.whole({ type: "simple", symbol: flat, cimSymbol: rich }).symbol, rich);
  assert.equal(S.whole({ type: "uniqueValue", uniqueValueInfos: [{ value: "a", symbol: flat, cimSymbol: rich }, { value: "b", symbol: flat }] })
    .uniqueValueInfos.map(e => e.symbol === rich).join(), "true,false");
  const plain = { type: "classBreaks", classBreakInfos: [{ symbol: flat }] };
  assert.equal(S.whole(plain), plain);
});

test("a layer's own geometry type picks the symbols that suit it", () => {
  assert.deepEqual(["esriGeometryPoint", "esriGeometryMultipoint", "esriGeometryPolyline", "esriGeometryPolygon"].map(C.kindOf), ["point", "point", "line", "polygon"]);
});
