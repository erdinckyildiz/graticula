// ArcGIS symbols and class renderers as OpenLayers styles, shared by the map viewer and the dashboard's map (D-502).
// `ol` is a fake whose constructors keep their options, so what would be drawn can be read back.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const S = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "esri-symbols.js"));

const kind = name => class { constructor(options) { this.kind = name; Object.assign(this, options); } };
const ol = { style: { Style: kind("Style"), Fill: kind("Fill"), Stroke: kind("Stroke"), Circle: kind("Circle"), Icon: kind("Icon") } };
const feature = values => ({ get: name => values[name] });
const fill = (rgb, outline) => ({ type: "esriSFS", style: "esriSFSSolid", color: [...rgb, 255], outline });

test("a fill whose outline is null, or whose outline colour is null, has no stroke", () => {
  assert.equal(S.symbolStyle(ol, fill([1, 2, 3], null), "#000").stroke, undefined);
  assert.equal(S.symbolStyle(ol, fill([1, 2, 3], { color: null, width: 1 }), "#000").stroke, undefined);
  const drawn = S.symbolStyle(ol, fill([1, 2, 3], { color: [9, 9, 9, 255], width: 3 }), "#000");
  assert.equal(drawn.stroke.color, "rgba(9, 9, 9, 1)");
  assert.equal(drawn.fill.color, "rgba(1, 2, 3, 1)");
});

test("the one-colour style draws points, lines and polygons alike", () => {
  const plain = S.plainStyle(ol, "#1f5fa8");
  assert.equal(plain.stroke.color, "#1f5fa8");
  assert.equal(plain.fill.color, "#1f5fa844");
  assert.equal(plain.image.kind, "Circle");
});

test("a picture marker is drawn as its picture, sized in points, and without a picture as nothing", () => {
  const icon = S.symbolStyle(ol, { type: "esriPMS", imageData: "AAAA", contentType: "image/png", width: 12, height: 12 }, "#000").image;
  assert.equal(icon.kind, "Icon");
  assert.equal(icon.src, "data:image/png;base64,AAAA");
  assert.ok(Math.abs(icon.width - 16) < 0.01);
  assert.equal(S.symbolStyle(ol, { type: "esriPMS", url: "x.png" }, "#000"), null);
});

test("a unique-value renderer matches a missing value to <Null>, then to the empty class, then to the default", () => {
  const renderer = {
    type: "uniqueValue", field1: "kind",
    defaultSymbol: fill([0, 0, 0]),
    uniqueValueInfos: [
      { value: "a", symbol: fill([1, 0, 0]) },
      { value: "", symbol: fill([2, 0, 0]) },
      { value: "<Null>", symbol: fill([3, 0, 0]) },
      { value: "a", symbol: fill([4, 0, 0]) },
    ],
  };
  const drawn = S.classStyle(ol, renderer, "#000");
  assert.deepEqual(drawn.fields, ["kind"]);
  assert.equal(drawn.style(feature({ kind: "a" })).fill.color, "rgba(4, 0, 0, 1)", "the last of two classes with one value");
  assert.equal(drawn.style(feature({ kind: null })).fill.color, "rgba(3, 0, 0, 1)");
  assert.equal(drawn.style(feature({ kind: "zz" })).fill.color, "rgba(0, 0, 0, 1)");
  delete renderer.defaultSymbol;
  renderer.uniqueValueInfos.splice(2, 1);
  const bare = S.classStyle(ol, renderer, "#000");
  assert.equal(bare.style(feature({})).fill.color, "rgba(2, 0, 0, 1)");
  assert.equal(bare.style(feature({ kind: "zz" })), null, "a value in no class and no default symbol is not drawn");
});

test("a class-break renderer sends values under minValue and over the last break to the default symbol", () => {
  const renderer = {
    type: "classBreaks", field: "n", minValue: 10,
    defaultSymbol: fill([0, 0, 0]),
    classBreakInfos: [{ classMaxValue: 50, symbol: fill([2, 0, 0]) }, { classMaxValue: 20, symbol: fill([1, 0, 0]) }],
  };
  const drawn = S.classStyle(ol, renderer, "#000");
  assert.equal(drawn.style(feature({ n: 15 })).fill.color, "rgba(1, 0, 0, 1)");
  assert.equal(drawn.style(feature({ n: 30 })).fill.color, "rgba(2, 0, 0, 1)");
  assert.equal(drawn.style(feature({ n: 5 })).fill.color, "rgba(0, 0, 0, 1)");
  assert.equal(drawn.style(feature({ n: 99 })).fill.color, "rgba(0, 0, 0, 1)");
  assert.equal(drawn.style(feature({ n: null })).fill.color, "rgba(0, 0, 0, 1)");
  assert.equal(S.classStyle(ol, { type: "simple", symbol: fill([1, 1, 1]) }, "#000"), null);
});

test("a legend swatch is the symbol's own: a picture marker's picture, a circle, and nothing unchecked goes in", () => {
  assert.equal(S.swatchHtml({ type: "esriPMS", imageData: "AAAA", contentType: "image/png" }, "#000"),
    '<img class="esw esw-pic" alt="" src="data:image/png;base64,AAAA">');
  assert.match(S.swatchHtml({ type: "esriSMS", color: [1, 2, 3, 255] }, "#000"), /border-radius:50%/);
  assert.match(S.swatchHtml(fill([1, 2, 3], null), "#000"), /border:1px solid transparent/);
  const hostile = S.swatchHtml({ type: "esriPMS", imageData: 'AA"><script>', contentType: "image/png" }, '"><b>');
  assert.doesNotMatch(hostile, /script|<b>/);
  assert.match(hostile, /background:#888/);
});

test("a layer drawn in its one colour has a swatch of that style: the translucent fill inside its outline", () => {
  assert.equal(S.plainSwatchCss("#b8422e"), "background:#b8422e44;border:2px solid #b8422e;box-sizing:border-box");
  assert.match(S.swatchHtml(undefined, "#b8422e"), /background:#b8422e44;border:2px solid #b8422e/);
  assert.match(S.swatchHtml({ type: "esriTS" }, "#b8422e"), /background:#b8422e44/);
  assert.equal(S.plainSwatchCss('"><b>'), "background:#88888844;border:2px solid #888888;box-sizing:border-box");
});
