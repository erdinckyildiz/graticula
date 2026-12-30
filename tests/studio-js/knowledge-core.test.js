// ADR-388 §5.6: what Studio's knowledge graph page knows without a page.
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const K = require("../../src/Graticula.Host/wwwroot/knowledge-core.js");

const graph = () => K.read({ entityTypes: [{ name: "Person", title: "name", key: "name", properties: [{ name: "name", required: true }, { name: "age", type: "integer" }] }, { name: "My Firm", properties: [{ name: "name" }] }],
  relationshipTypes: [{ name: "Knows", from: ["Person"], to: ["Person"] }, { name: "Works", from: ["Person"], to: ["My Firm"] }, { name: "Any" }] });

test("a graph is read with every list there and written with nothing that says nothing", () => {
  const g = graph();
  assert.equal(g.entityTypes[1].label, "My Firm");
  assert.deepEqual(K.read(null).entityTypes, []);
  const w = K.written(g);
  assert.equal(w.charts, undefined);
  assert.equal(w.entityTypes[1].key, undefined);
  assert.equal(w.entityTypes[0].properties[1].required, undefined);
});

test("a name is one of its own, in the letters of its language", () => {
  assert.equal(K.nameOf("Su şebekesi", []), "Su_şebekesi");
  assert.equal(K.nameOf("Su şebekesi", ["su_ŞEBEKESI".toLowerCase()]), "Su_şebekesi_2");
  assert.equal(K.nameOf("123", []), "Type");
});

test("what the types lack is found, and which relationships may be", () => {
  const g = graph();
  assert.equal(K.problem(g), null);
  g.entityTypes[1].properties.push({ name: "Name", label: "x", type: "text", options: [] });
  assert.deepEqual(K.problem(g), { list: "entityTypes", at: 1, property: 1, why: "property-twice" });
  assert.deepEqual(K.between(graph(), "Person", "My Firm").map(r => r.name), ["Works", "Any"]);
  assert.equal(K.titleOf(graph(), { type: "Person", properties: { name: "Ada" } }), "Ada");
  assert.equal(K.titleOf(graph(), { type: "Person", properties: {} }), "");
  assert.match(K.examples(graph())[1][1], /\(a:Person\)-\[r:Knows\]->\(b:Person\)/);
  assert.equal(K.quoted("My Firm"), "`My Firm`");
});

test("a chart comes out the same each time, with no two entities on one another", () => {
  const make = () => { const nodes = Array.from({ length: 60 }, (_, i) => ({ id: `n${i}` })), links = nodes.slice(1).map((n, i) => ({ id: `l${i}`, from: `n${Math.floor(i / 3)}`, to: n.id })); return [nodes, links]; };
  const [a, la] = make(), [b, lb] = make();
  K.arrange(a, la, { free: true }); K.arrange(b, lb, { free: true });
  assert.deepEqual(a, b);
  let close = 0;
  for (const n of a) for (const m of a) if (n.id < m.id && Math.abs(n.x - m.x) < 60 && Math.abs(n.y - m.y) < 36) close++;
  assert.ok(close <= 2, `${close} pairs too close`);
  for (const n of a) assert.ok(Number.isFinite(n.x) && Number.isFinite(n.y));
});

test("what is on a chart stays where it is when something is added", () => {
  const nodes = [{ id: "a", x: 0, y: 0 }, { id: "b", x: 200, y: 0 }];
  K.arrange([...nodes, { id: "c" }, { id: "d" }], [{ from: "a", to: "c" }, { from: "a", to: "d" }]);
  assert.deepEqual(nodes, [{ id: "a", x: 0, y: 0 }, { id: "b", x: 200, y: 0 }]);
});

test("several relationships between the same two do not cover one another", () => {
  const l = K.lines([{ id: "a", x: 0, y: 0 }, { id: "b", x: 200, y: 0 }], [{ id: 1, from: "a", to: "b" }, { id: 2, from: "b", to: "a" }, { id: 3, from: "a", to: "a" }]);
  assert.equal(new Set(l.map(x => x.path)).size, 3);
  assert.notEqual(l[0].y, l[1].y);
});

test("CSV is read with its marks and written with nothing a spreadsheet runs", () => {
  assert.deepEqual(K.csv('\ufeffad;"no; x"\r\n"Ali ""Can""";007\r\n\r\n').rows, [{ ad: 'Ali "Can"', "no; x": "007" }]);
  assert.deepEqual(K.csv("a,a,\n1,2,3").columns, ["a", "a_2", "column_3"]);
  assert.deepEqual(K.csv("").columns, []);
  assert.equal(K.sheet(["a"], [["=1+1"], [-5], ['x "y"'], [null]]), "\ufeffa\r\n'=1+1\r\n-5\r\n\"x \"\"y\"\"\"\r\n\r\n");
});

test("a file is read in the letters it was written in, and what is no text is refused", () => {
  const b = (...v) => Uint8Array.from(v);
  assert.deepEqual(K.decode(new TextEncoder().encode("Şule"), null, "tr"), { text: "Şule", encoding: "utf-8" });
  assert.deepEqual(K.decode(b(0xde, 0x75), null, "tr"), { text: "Şu", encoding: "windows-1254" });
  assert.equal(K.decode(b(0xde, 0x75), null, "de").text, "Þu");
  assert.equal(K.decode(b(0xde, 0x75), "windows-1254", "de").text, "Şu");
  assert.equal(K.decode(b(0xff, 0xfe, 0x5e, 0x01)).text, "Ş");
  assert.equal(K.decode(b(0x50, 0x4b, 3, 4, 0, 0)), null);
});

test("a name that would stand on another one is left out, the more important one kept", () => {
  const at = (id, x) => ({ id, x, y: 0, width: 50, height: 15 });
  assert.deepEqual([...K.legible([at("a", 0), at("b", 40), at("c", 90)])], ["a", "c"]);
  // Nor on another one's circle; its own is above it.
  assert.deepEqual([...K.legible([at("a", 0), at("c", 90)], [{ id: "a", x: 0, y: 0, r: 20 }, { id: "x", x: 130, y: 0, r: 20 }])], ["a"]);
  assert.deepEqual([...K.roomy([{ id: "a", x: 0, y: 0 }, { id: "b", x: 30, y: 0 }, { id: "c", x: 500, y: 0 }], 20, 5)], [["a", 15], ["b", 15], ["c", 20]]);
});

test("a table becomes a type, with a key that tells its rows apart", () => {
  assert.deepEqual([["1", "2"], ["1.5", "2"], ["007"], ["2026-01-02"], ["yes", "no"], ["https://a.b/c"], ["", null], ["a"]].map(K.guess), ["integer", "number", "text", "date", "yesno", "link", "text", "text"]);
  const made = K.typeFrom("Vana", { columns: ["no", "Vana adı", "tarih"], rows: [{ no: 1, "Vana adı": "A", tarih: 0 }, { no: 2, "Vana adı": "A", tarih: 86400000 }], types: { tarih: "date" } }, []);
  assert.equal(made.type.key, "no");
  assert.equal(made.type.title, "Vana_adı");
  assert.deepEqual(K.entitiesFrom(made.type, made.columns, [{ no: 2, "Vana adı": "", tarih: 86400000 }]), [{ type: "Vana", properties: { no: 2, tarih: "1970-01-02" } }]);
  const r = K.relationsFrom({ name: "Knows", properties: [] }, {}, [{ a: 1, b: " x " }, { a: "", b: "y" }], { from: "P", to: "P", fromColumn: "a", toColumn: "b" });
  assert.deepEqual(r, { relations: [{ type: "Knows", from: { type: "P", key: "1" }, to: { type: "P", key: "x" }, properties: {} }], left: 1 });
});

test("an answer's entities are found however deep, each once", () => {
  const e = id => ({ object: "entity", id }), r = { object: "relationship", id: "r" };
  const got = K.found([[e("a"), { object: "path", path: [e("a"), r, e("b")] }], [[e("b")], 3]]);
  assert.deepEqual([got.entities.map(x => x.id), got.relations.length], [["a", "b"], 1]);
});
