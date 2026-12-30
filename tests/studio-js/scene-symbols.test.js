// ADR-375: what a scene reads of light and of being behind things, in the web scene's symbols.
const test = require("node:test");
const assert = require("node:assert");
const vm = require("node:vm");
const fs = require("node:fs");
const path = require("node:path");
const at = name => path.join(__dirname, "../../src/Graticula.Host/wwwroot", name);

const document = { currentScript: null, baseURI: "https://here.test/studio/scene.html", querySelector: () => null, createElement: () => ({}), head: { append() {} } };
const box = vm.createContext({ console, URL, URLSearchParams, setTimeout, clearTimeout, location: new URL("https://here.test/studio/scene.html"), document, addEventListener() {}, matchMedia: () => ({ matches: false }) });
box.window = box; box.globalThis = box; box.self = box;
for (const f of ["esri-symbols.js", "graticula.js", "graticula-scene.js"]) vm.runInContext(fs.readFileSync(at(f), "utf8"), box, { filename: f });
const G = box.Graticula, plain = v => JSON.parse(JSON.stringify(v));

const label = symbol => plain(G.labelOf([{ labelExpressionInfo: { expression: "$feature.name" }, symbol }]));

test("a scene's label is read from its text layer: size, colour, halo and what is seen of it behind things", () => {
  const l = label({ type: "LabelSymbol3D", symbolLayers: [{ type: "Text", size: 14, material: { color: [200, 0, 0] }, halo: { color: [255, 255, 0], size: 1 }, occludedVisibility: { mode: "adaptive" } }] });
  assert.deepStrictEqual([l.field, l.size, l.behind], ["name", 14, "adaptive"]);
  assert.match(l.colour, /200, 0, 0/);
  assert.match(l.halo, /255, 255, 0/);
});

test("a map's label is read as before, and says nothing of being behind things", () => {
  const l = label({ type: "esriTS", color: [0, 0, 255, 255], font: { size: 9 } });
  assert.deepStrictEqual([l.size, l.behind, l.halo], [9, null, null]);
});

const point = layer => G.scene.paintOf({ type: "PointSymbol3D", symbolLayers: [layer] });

test("a solid gives light by its material's emissive strength; one without it gives none", () => {
  const ball = { type: "Object", height: 2, resource: { primitive: "sphere" }, material: { color: [0, 160, 255], emissive: { strength: 1.5, source: "color" } } };
  assert.strictEqual(point(ball).glow, 1.5);
  assert.ok(!point({ ...ball, material: { color: [0, 160, 255] } }).glow);
});

test("an icon keeps how it is seen behind things, and a glTF model its address", () => {
  assert.strictEqual(point({ type: "Icon", size: 12, resource: { primitive: "circle" }, occludedVisibility: { mode: "hidden" } }).behind, "hidden");
  assert.strictEqual(point({ type: "Object", height: 3, resource: { href: "https://here.test/tree.glb" } }).model, "https://here.test/tree.glb");
});
