// What Graticula Field asks of a web map (field-core.js, ADR-399): a layer and its map form as graticula-form/1, what the form's Arcade
// says, and a feature's card. Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const at = f => path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", f);
const C = require(at("field-core.js")), F = require(at("form-info.js"));

const INFO = {
  geometryType: "esriGeometryPoint", objectIdField: "objectid", globalIdField: "globalid", supportsApplyEditsWithGlobalIds: true, hasAttachments: true, capabilities: "Query,Create,Update",
  editFieldsInfo: { creatorField: "created_user" }, typeIdField: "kind",
  fields: [
    { name: "objectid", type: "esriFieldTypeOID" }, { name: "globalid", type: "esriFieldTypeGlobalID" }, { name: "created_user", type: "esriFieldTypeString" },
    { name: "name", alias: "Name", type: "esriFieldTypeString", length: 40, nullable: false },
    { name: "kind", alias: "Kind", type: "esriFieldTypeInteger" },
    { name: "state", alias: "State", type: "esriFieldTypeString", domain: { type: "codedValue", codedValues: [{ code: "ok", name: "Good" }] } },
    { name: "height", alias: "Height", type: "esriFieldTypeDouble", domain: { type: "range", range: [0, 50] }, defaultValue: 2.5 },
    { name: "seen", alias: "Seen", type: "esriFieldTypeDate" }, { name: "day", type: "esriFieldTypeDateOnly" }, { name: "sealed", type: "esriFieldTypeString", editable: false },
  ],
  types: [
    { id: 1, name: "Oak", domains: { state: { type: "codedValue", codedValues: [{ code: "a", name: "Acorns" }] } }, templates: [{ name: "Young oak", prototype: { attributes: { name: "Oak (new)", sealed: "x" } } }] },
    { id: 2, name: "Pine", domains: {}, templates: [] },
  ],
};
const make = o => C.formDoc({ id: "x", title: "Trees", url: "/t/0", info: INFO, ...o });
const byName = doc => Object.fromEntries(doc.form.root.body.map(n => [n.name, n]));

test("a layer without a form asks its editable fields, its place first and its photo last", () => {
  const { doc, start, arcade } = make({ attributes: C.templates(INFO)[0].attributes }), q = byName(doc);
  assert.deepEqual(doc.form.root.body.map(n => n.name), ["__place", "name", "kind", "state", "height", "seen", "day", "__photo"]);
  assert.equal(q.name.required, "yes");
  assert.equal(q.name.constraint, "string-length(.) <= 40");
  assert.equal(q.height.constraint, ". >= 0 and . <= 50");
  assert.deepEqual([q.seen.type, q.day.type, q.day.parameters.as], ["dateTime", "date", "dateText"]);
  assert.deepEqual(start, { height: 2.5, name: "Oak (new)", kind: 1 });
  assert.equal(arcade, false);
  assert.deepEqual(doc.publication.layers[0].attachments, ["__photo"]);
  assert.equal(doc.publication.layers[0].globalId, "globalid");
});

test("a list follows the feature's type, and the type is asked by name", () => {
  const { doc } = make({}), q = byName(doc);
  assert.deepEqual(doc.form.choices.kind.map(c => c.labels[""]), ["Oak", "Pine"]);
  assert.equal(q.state.choiceFilter, "kind = ${kind}");
  assert.deepEqual(doc.form.choices.state.map(c => [c.name, c.filters.kind]), [["a", "1"], ["ok", "2"], ["ok", ""]]);
});

test("one template for each type, a type without one by its own name, and the layer where there is neither", () => {
  assert.deepEqual(C.templates(INFO).map(t => [t.name, t.attributes.kind]), [["Young oak", 1], ["Pine", 2]]);
  assert.deepEqual(C.templates({ fields: [] }), [{ key: "0", name: "", attributes: {} }]);
});

const FORM = {
  formElements: [
    { type: "group", label: "About", formElements: [
      { type: "field", fieldName: "name", label: "What is it", hint: "Its plate", inputType: { type: "barcode-scanner" } },
      { type: "field", fieldName: "height", label: "Height", visibilityExpression: "tall", requiredExpression: "expr/system/true" },
    ] },
    { type: "text", text: "**{name}** is here" },
    { type: "field", fieldName: "state", label: "State", visibilityExpression: "expr/system/false" },
    { type: "field", fieldName: "nothing", label: "Gone" }, { type: "relationship", relationshipId: 0 },
  ],
  expressionInfos: [{ name: "tall", expression: "$feature.name == 'oak'", returnType: "boolean" }],
};

test("a map's form keeps its groups, labels, hints and inputs, and leaves its Arcade to be calculated", () => {
  const { doc, arcade, left } = make({ formInfo: FORM, attributes: { kind: 1 } }), q = byName(doc);
  assert.equal(arcade, true);
  assert.deepEqual(left, ["field", "related"]);
  const [name, height] = q.g0.body;
  assert.deepEqual([name.type, name.labels[""], name.hints[""]], ["barcode", "What is it", "Its plate"]);
  assert.equal(height.required, "yes");
  assert.equal(q.state.type, "hidden");
  // What the template gives is kept though the form does not ask it.
  assert.equal(q.kind.type, "hidden");
});

test("the form's Arcade is answered from the values as they are", () => {
  const form = F.compile(FORM), ask = (name, before) => C.rules({ form, info: INFO, values: { name, height: 3 }, before });
  const oak = ask("oak"), pine = ask("pine", oak.shown);
  assert.equal(oak.rules.height.visible, true);
  assert.equal(pine.rules.height.visible, false);
  assert.deepEqual(pine.values, { height: null });
  assert.equal(oak.rules.t1.label, "**oak** is here");
  assert.ok(oak.problems.length);
});

test("a card says what the pop-up says, and every field where there is none", () => {
  const attributes = { objectid: 4, name: "Oak", kind: 1, state: "a", height: 3.14159 };
  assert.deepEqual(C.card({ attributes, info: { ...INFO, displayField: "name" }, title: "Trees" }).parts[0].rows.map(r => r.value), ["Oak", "Oak", "Acorns", "3.14159"]);
  const card = C.card({ attributes, info: INFO, title: "Trees", popup: { title: "{name}, {expression/e}", fieldInfos: [{ fieldName: "height", label: "High", format: { places: 1 } }, { fieldName: "kind", visible: false }], expressionInfos: [{ name: "e", expression: "$feature.kind + 1" }], mediaInfos: [{ type: "image" }] } });
  assert.equal(card.title, "Oak, 2");
  assert.deepEqual(card.parts, [{ rows: [{ label: "High", value: "3.1", link: undefined }] }]);
  assert.equal(card.left, 1);
});

test("a hidden group hides its layers, and a place of many parts is not changed", () => {
  assert.deepEqual(C.layersOf({ operationalLayers: [{ id: "g", layerType: "GroupLayer", visibility: false, layers: [{ id: "a" }] }, { id: "b" }] }).map(l => [l.op.id, l.visible]), [["a", false], ["b", true]]);
  assert.equal(C.editablePlace({ paths: [[[0, 0], [1, 1]]] }), true);
  assert.equal(C.editablePlace({ paths: [[[0, 0], [1, 1]], [[2, 2], [3, 3]]] }), false);
});

test("an area's rows answer a layer's query as the server would", () => {
  const rows = { objectIdFieldName: "fid", geometryType: "esriGeometryPoint", fields: [{ name: "fid" }], features: [[1, 27, 38], [2, 27.5, 38.5], [3, 30, 40]].map(([fid, lon, lat]) => { const [x, y] = C.mercator([lon, lat]); return { attributes: { fid, name: `n${fid}` }, geometry: { x, y } }; }) };
  const ask = o => C.keptAnswer(rows, new URLSearchParams(o)), ids = a => a.features.map(f => f.attributes.fid);
  const box = [...C.mercator([26, 37]), ...C.mercator([28, 39])].join(",");
  assert.deepEqual(ids(ask({ geometry: box, outSR: 3857 })), [1, 2]);
  assert.equal(ask({ geometry: box }).exceededTransferLimit, undefined);
  const cut = ask({ geometry: box, resultRecordCount: 1 }); assert.deepEqual([ids(cut), cut.exceededTransferLimit], [[1], true]);
  const one = ask({ objectIds: 3, outSR: 4326 }); assert.deepEqual(ids(one), [3]); assert.equal(one.spatialReference.wkid, 4326);
  assert.ok(Math.abs(one.features[0].geometry.x - 30) < 1e-9 && Math.abs(one.features[0].geometry.y - 40) < 1e-9);
  one.features[0].attributes.name = "changed"; assert.equal(ids(ask({})).length, 3); assert.equal(rows.features[2].attributes.name, "n3");
  const line = { objectIdFieldName: "fid", features: [{ attributes: { fid: 9 }, geometry: { paths: [[[0, 0, 5], [100, 100, 6]]] } }, { attributes: { fid: 10 }, geometry: null }] };
  assert.equal(C.keptAnswer(line, new URLSearchParams({ geometry: "90,0,200,10" })).features.length, 1);
  assert.equal(C.keptAnswer(line, new URLSearchParams({ objectIds: "9", outSR: 4326 })).features[0].geometry.paths[0][1][2], 6);
});

test("the tiles of an area are counted and named from the world down", () => {
  const all = []; assert.equal(C.tilesIn([1, 1, 2, 2], 2, (z, x, y) => all.push(`${z}/${x}/${y}`)), 3); assert.deepEqual(all, ["0/0/0", "1/1/0", "2/2/1"]);
  assert.equal(C.tilesIn([-20037508, -20037508, 20037508, 20037508], 2), 21);
  const box = [...C.mercator([27, 38]), ...C.mercator([27.2, 38.2])]; let n = 0; const count = C.tilesIn(box, 14, () => n++); assert.equal(count, n); assert.ok(count > 100 && count < 220, String(count));
});
