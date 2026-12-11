// Vector tiles drawn by their style (D-605): vector-tiles.js, which the map viewer (webmap.js) and a dashboard's map
// (dashboard.js) both use, so a web map's vector-tile basemap looks the same in both.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const W = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const VT = require(path.join(W, "vector-tiles.js"));

/** Just enough of OpenLayers to see what is built: classes that keep what they were given. */
function fakeOl() {
  class Kept { constructor(options) { Object.assign(this, options); } }
  class VectorTile extends Kept { setStyle(style) { this.style = style; } getSource() { return this.source; } }
  const hex = c => {
    const m = /^#([0-9a-f]{6})$/i.exec(c);
    if (!m) throw new Error("not a colour");
    const n = parseInt(m[1], 16);
    return [n >> 16, (n >> 8) & 255, n & 255, 1];
  };
  return {
    layer: { VectorTile },
    source: { VectorTile: Kept },
    format: { MVT: Kept },
    color: { asArray: hex },
    style: { Style: Kept, Fill: Kept, Stroke: Kept, Circle: Kept },
  };
}

const feature = props => ({ get: k => props[k], getType: () => props.$type || "Polygon" });

test("legacy filters read a feature's properties and its geometry type; one not understood lets it through", () => {
  const f = feature({ kind: "park", rank: 3 });
  assert.equal(VT.glFilter(["==", "kind", "park"], f), true);
  assert.equal(VT.glFilter(["in", "kind", "school", "park"], f), true);
  assert.equal(VT.glFilter(["all", ["==", "$type", "Polygon"], [">=", "rank", 4]], f), false);
  assert.equal(VT.glFilter(["none", ["==", "kind", "road"]], f), true);
  assert.equal(VT.glFilter(["whatever"], f), true);
});

test("expressions: match, concat, step and interpolate over numbers and colours", () => {
  const ol = fakeOl();
  const f = feature({ kind: "park", a: 1, b: "x", pop: 150 });
  assert.equal(VT.glEval(["match", ["get", "kind"], "park", "#00ff00", "#000000"], f, 10, ol), "#00ff00");
  assert.equal(VT.glEval(["concat", ["to-string", ["get", "a"]], ",", ["get", "b"]], f, 10, ol), "1,x");
  assert.equal(VT.glEval(["step", ["get", "pop"], "s", 100, "m", 200, "l"], f, 10, ol), "m");
  assert.equal(VT.glEval(["interpolate", ["linear"], ["zoom"], 0, 1, 10, 3], f, 5, ol), 2);
  assert.deepEqual(VT.glEval(["interpolate", ["linear"], ["zoom"], 0, "#000000", 10, "#ffffff"], f, 5, ol), [128, 128, 128, 1]);
  assert.equal(VT.glValue({ stops: [[0, 1], [8, 2], [12, 4]] }, 10, 9, f, ol), 2);
  assert.deepEqual(VT.glColour("#ff0000", 0.5, ol), [255, 0, 0, 0.5]);
});

test("a style draws each feature by its source layer, zoom and filter, with the class its match gives it", () => {
  const ol = fakeOl();
  const draw = VT.glStyle(ol, { layers: [
    { id: "land", type: "fill", "source-layer": "parcels", paint: { "fill-color": ["match", ["get", "use"], "park", "#00ff00", "#cccccc"] } },
    { id: "edge", type: "line", "source-layer": "parcels", minzoom: 12, paint: { "line-color": "#333333", "line-width": 2 } },
    { id: "names", type: "symbol", "source-layer": "parcels" },
  ] });
  const resolutionAt = z => 156543.03392804097 / 2 ** z;
  const park = feature({ layer: "parcels", use: "park" });
  const drawn = draw(park, resolutionAt(10));
  assert.equal(drawn.length, 1, "the line starts at zoom 12; a symbol layer is not drawn");
  assert.deepEqual(drawn[0].fill.color, [0, 255, 0, 1]);
  assert.equal(draw(park, resolutionAt(13)).length, 2);
  assert.deepEqual(draw(feature({ layer: "parcels", use: "home" }), resolutionAt(10))[0].fill.color, [204, 204, 204, 1]);
  assert.equal(draw(feature({ layer: "roads" }), resolutionAt(13)).length, 0);
});

test("a basemap entry's service: from its style's address, else its url, else its id on this server", () => {
  const origin = "https://gis.example";
  assert.equal(VT.serviceOf({ styleUrl: "https://a.example/rest/services/ground/VectorTileServer/resources/styles/root.json" }, origin),
    "https://a.example/rest/services/ground/VectorTileServer");
  assert.equal(VT.serviceOf({ url: "https://b.example/rest/services/x/VectorTileServer/" }, origin), "https://b.example/rest/services/x/VectorTileServer");
  assert.equal(VT.serviceOf({ id: "hosted/ground" }, origin), "https://gis.example/rest/services/hosted/ground/VectorTileServer");
});

test("a basemap's vector tile layers are drawn plain, then by the style each one reads; one that fails stays plain and says so", async () => {
  const ol = fakeOl();
  const style = { layers: [{ id: "f", type: "fill", paint: { "fill-color": "#123456" } }] };
  const asked = [];
  const told = [];
  const built = VT.basemapLayers(ol, [
    { layerType: "VectorTileLayer", styleUrl: "https://s.example/rest/services/a/VectorTileServer/resources/styles/root.json" },
    { layerType: "OpenStreetMap" },
    { layerType: "VectorTileLayer", id: "hosted/b", visibility: false, opacity: 0.5 },
  ], {
    origin: "https://s.example",
    plainStyle: "plain",
    fetchJson: async url => { asked.push(url); if (url.includes("/b/")) throw new Error("403"); return style; },
    onLayer: (held, doc, error) => told.push([held.service, !!doc, error && error.message]),
  });
  assert.equal(built.length, 2, "the OpenStreetMap entry is not a vector tile layer");
  assert.equal(built[0].layer.style, "plain");
  assert.equal(built[0].layer.source.url, "https://s.example/rest/services/a/VectorTileServer/tile/{z}/{y}/{x}.pbf");
  assert.equal(built[1].layer.visible, false);
  assert.equal(built[1].layer.opacity, 0.5);
  await built[0].style;
  await assert.rejects(built[1].style, /403/);
  assert.equal(typeof built[0].layer.style, "function", "drawn by its style once read");
  assert.equal(built[1].layer.style, "plain");
  assert.deepEqual(asked, ["https://s.example/rest/services/a/VectorTileServer/resources/styles/root.json",
    "https://s.example/rest/services/hosted/b/VectorTileServer/resources/styles/root.json"]);
  assert.deepEqual(told, [["https://s.example/rest/services/a/VectorTileServer", true, null],
    ["https://s.example/rest/services/hosted/b/VectorTileServer", false, "403"]]);
});
