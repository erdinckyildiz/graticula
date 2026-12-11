// Authoring a pop-up made of elements (D-604): popup-elements-author.js, which the Pop-up panel's element designer
// (webmap-popup-designer.js) uses to add, move, check and write `popupInfo.popupElements` —
// developers.arcgis.com/web-map-specification/objects/popupElement/.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const W = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const A = require(path.join(W, "arcade.js"));
const PA = require(path.join(W, "popup-arcade.js"));
const PE = require(path.join(W, "popup-elements.js"));
const AU = require(path.join(W, "popup-elements-author.js"));

const facts = {
  fieldNames: ["objectid", "name", "pop", "households", "photo"],
  expressionNames: ["density"],
  relationshipIds: [0, 2],
  popupMediaInfos: [],
  compile: code => A.compile(code),
};

test("a new element of each kind is one the specification describes, and an unknown kind is refused", () => {
  assert.deepEqual(AU.blank("text"), { type: "text", text: "" });
  assert.deepEqual(AU.blank("fields"), { type: "fields" });
  assert.deepEqual(AU.blank("media"), { type: "media", mediaInfos: [] });
  assert.deepEqual(AU.blank("attachments"), { type: "attachments", displayType: "auto" });
  assert.deepEqual(AU.blank("relationship", { relationships: [{ id: 2, name: "inspections" }] }), { type: "relationship", relationshipId: 2, displayCount: 3 });
  assert.deepEqual(AU.blank("expression").expressionInfo.returnType, "dictionary");
  assert.throws(() => AU.blank("utilityNetworkAssociations"), /cannot be added/);
  assert.deepEqual(AU.blankMedia("image").value, { sourceURL: "", linkURL: "" });
  assert.deepEqual(AU.blankMedia("piechart").value, { fields: [] });
  assert.throws(() => AU.blankMedia("video"), /cannot be added/);
});

test("a pop-up switched to elements starts from what it showed", () => {
  assert.deepEqual(AU.starting(null), [{ type: "fields", fieldInfos: [] }]);
  assert.deepEqual(AU.starting({ fieldInfos: [] }), [{ type: "fields", fieldInfos: [] }]);
  assert.deepEqual(AU.starting({ description: "<b>{name}</b>" }), [{ type: "text", text: "<b>{name}</b>" }]);
  assert.deepEqual(AU.starting({ mediaInfos: [{ type: "image", value: { sourceURL: "{photo}" } }] }), [{ type: "fields", fieldInfos: [] }, { type: "media" }]);
  const own = { popupElements: [{ type: "text", text: "a" }, null, { type: "fields" }] };
  const copy = AU.starting(own);
  assert.deepEqual(copy, [{ type: "text", text: "a" }, { type: "fields", fieldInfos: [] }]);
  copy[0].text = "changed";
  assert.equal(own.popupElements[0].text, "a", "the draft is a copy: the map's pop-up changes only on Apply");
});

test("every fields element owns its list: the fields the pop-up showed, with their labels and formats, else every field", () => {
  const fields = [{ name: "name", alias: "Name" }, { name: "pop", alias: "Population" }];
  assert.deepEqual(AU.starting(null, fields), [{ type: "fields", fieldInfos: [
    { fieldName: "name", label: "Name", visible: true }, { fieldName: "pop", label: "Population", visible: true }] }]);
  const popup = { fieldInfos: [
    { fieldName: "pop", label: "People", visible: true, format: { places: 0, digitSeparator: true } },
    { fieldName: "name", visible: false },
  ] };
  assert.deepEqual(AU.seedFieldInfos(popup, fields), [{ fieldName: "pop", label: "People", visible: true, format: { places: 0, digitSeparator: true } }]);
  const mapViewer = AU.starting({ ...popup, popupElements: [{ type: "fields" }, { type: "fields", fieldInfos: [{ fieldName: "name", visible: true }] }] }, fields);
  assert.equal(mapViewer[0].fieldInfos[0].label, "People", "an element Map Viewer wrote without a list takes the pop-up's");
  assert.deepEqual(mapViewer[1].fieldInfos, [{ fieldName: "name", visible: true }], "one with its own keeps it");
});

test("a fields element's rows move among those shown and take a label and a format; a format that says nothing goes", () => {
  const element = { type: "fields", fieldInfos: [
    { fieldName: "name", visible: true }, { fieldName: "photo", visible: false }, { fieldName: "pop", visible: true }] };
  assert.equal(AU.moveField(element, "name", -1), false, "the first row does not move up");
  assert.equal(AU.moveField(element, "POP", -1), true);
  assert.deepEqual(element.fieldInfos.map(f => f.fieldName), ["pop", "photo", "name"], "the hidden row is stepped over");
  assert.equal(AU.moveField(element, "name", 1), false);
  assert.equal(AU.moveField(element, "nope", 1), false);
  assert.equal(AU.setFieldProperty(element, "pop", "label", "People"), true);
  assert.equal(AU.setFieldProperty(element, "pop", "format", { places: 1, digitSeparator: true }), true);
  assert.deepEqual(element.fieldInfos[0], { fieldName: "pop", visible: true, label: "People", format: { places: 1, digitSeparator: true } });
  AU.setFieldProperty(element, "pop", "format", null);
  assert.equal("format" in element.fieldInfos[0], false);
  assert.equal(AU.setFieldProperty(element, "nope", "label", "x"), false);
});

test("move shifts an element and stops at the ends", () => {
  const list = ["a", "b", "c"];
  assert.equal(AU.move(list, 0, -1), 0);
  assert.equal(AU.move(list, 2, 1), 2);
  assert.equal(AU.move(list, 0, 1), 1);
  assert.deepEqual(list, ["b", "a", "c"]);
  assert.equal(AU.move(list, 2, -1), 1);
  assert.deepEqual(list, ["b", "c", "a"]);
});

test("keywords are read from a comma-separated list", () => {
  assert.deepEqual(AU.listOf(" before, after,,before , "), ["before", "after"]);
  assert.deepEqual(AU.listOf(""), []);
});

test("Apply's checks name each element that cannot be written, by its number and kind", () => {
  assert.deepEqual(AU.problems([], facts), [{ index: -1, media: null, control: "add", text: "The pop-up has no elements. Add one, or choose A list of fields." }]);
  const said = AU.problems([
    { type: "text", text: "  " },
    { type: "fields", fieldInfos: [] },
    { type: "media", mediaInfos: [] },
    { type: "media", mediaInfos: [{ type: "image", value: { sourceURL: "" } }, { type: "barchart", value: { fields: [] } }, { type: "piechart", value: { fields: ["pop", "nope"] } }] },
    { type: "relationship", relationshipId: 7 },
    { type: "expression", expressionInfo: { expression: "return {" } },
    { type: "expression", expressionInfo: { expression: "" } },
    { type: "text", text: "{name} {missing} {expression/density} {expression/gone}" },
  ], facts);
  // Each says where it is mended — the element, the media and the control — so a refused Apply can go there.
  assert.deepEqual(said.slice(0, 4).map(p => [p.index, p.media, p.control]), [[0, null, "text"], [1, null, "field"], [2, null, "mediaKind"], [3, 0, "mSource"]]);
  assert.deepEqual(said.map(p => p.text.replace(/: It does not compile.*|does not compile: .*/, "does not compile")), [
    "Element 1 (Text) has no text.",
    "Element 2 (Fields) shows no fields. Tick one.",
    "Element 3 (Media) has no image or chart. Add one.",
    "Element 4 (Media): image 1 has no address.",
    "Element 4 (Media): bar chart 2 shows no field.",
    "Element 4 (Media): pie chart 3 names nope, which is not a field of this layer.",
    "Element 5 (Related records) names no relationship of this layer. Choose one.",
    "Element 6 (Arcade element) does not compile",
    "Element 7 (Arcade element) has no expression.",
    "Element 8 (Text): {missing} in its text is not a field or an expression of this pop-up.",
    "Element 8 (Text): {expression/gone} in its text is not a field or an expression of this pop-up.",
  ]);
  assert.deepEqual(AU.problems([{ type: "relationship", relationshipId: null }], { ...facts, relationshipIds: [] }).map(p => p.text),
    ["Element 1 (Related records) needs a relationship, and this layer has none."]);
});

test("elements a reader completes pass the checks; a media element without its own list reads the pop-up's", () => {
  const good = [
    { type: "text", text: "<p>{NAME} has {pop} people, {expression/density} a hectare.</p>" },
    { type: "fields", fieldInfos: [{ fieldName: "pop", visible: true }, { fieldName: "expression/density", visible: true }] },
    { type: "media", mediaInfos: [{ type: "columnchart", value: { fields: ["pop", "households"], normalizeField: "households" } }] },
    { type: "attachments", displayType: "list", attachmentKeywords: ["before"] },
    { type: "relationship", relationshipId: 2 },
    { type: "expression", expressionInfo: { expression: "return { type: 'text', text: 'x' };" } },
    { type: "utilityNetworkAssociations" },
  ];
  assert.deepEqual(AU.problems(good, facts), []);
  assert.deepEqual(AU.problems([{ type: "media" }], { ...facts, popupMediaInfos: [{ type: "image" }] }), []);
  assert.deepEqual(AU.problems([{ type: "media" }], facts).map(p => p.text), ["Element 1 (Media) has no image or chart. Add one."]);
});

test("clean leaves out what a reader left empty and writes an expression element's dictionary return type", () => {
  assert.deepEqual(AU.clean({ type: "fields", title: " ", description: "" }), { type: "fields" });
  assert.deepEqual(AU.clean({ type: "attachments", displayType: "auto", attachmentKeywords: [], attachmentTypes: [] }), { type: "attachments", displayType: "auto" });
  assert.deepEqual(AU.clean({ type: "relationship", relationshipId: 0, displayCount: "x" }), { type: "relationship", relationshipId: 0 });
  assert.deepEqual(AU.clean({ type: "expression", expressionInfo: { title: "", expression: " return 1 " } }),
    { type: "expression", expressionInfo: { expression: "return 1", returnType: "dictionary" } });
  const media = AU.clean({ type: "media", mediaInfos: [
    { type: "image", title: "Photo", caption: "", altText: "", value: { sourceURL: " {photo} ", linkURL: "" } },
    { type: "piechart", value: { fields: ["pop"], normalizeField: undefined } },
  ] });
  assert.deepEqual(media.mediaInfos[0], { type: "image", title: "Photo", caption: "", value: { sourceURL: "{photo}" } });
  assert.deepEqual(media.mediaInfos[1], { type: "piechart", title: "", caption: "", value: { fields: ["pop"] } });
});

test("a fields element's own list keeps its rows' labels; a chart's fields keep the order they were chosen in", () => {
  const element = { type: "fields", fieldInfos: [{ fieldName: "pop", label: "People", visible: true, format: { places: 0 } }] };
  AU.toggleField(element, "name", true, "Name");
  AU.toggleField(element, "POP", true, "ignored");
  assert.deepEqual(element.fieldInfos, [
    { fieldName: "pop", label: "People", visible: true, format: { places: 0 } },
    { fieldName: "name", label: "Name", visible: true },
  ]);
  AU.toggleField(element, "pop", false);
  assert.deepEqual(element.fieldInfos.map(f => f.fieldName), ["name"]);
  const chart = { type: "barchart", value: { fields: ["households"] } };
  AU.toggleChartField(chart, "pop", true);
  AU.toggleChartField(chart, "households", false);
  AU.toggleChartField(chart, "households", true);
  assert.deepEqual(chart.value.fields, ["pop", "households"]);
  assert.deepEqual(AU.retypeMedia(chart, "linechart").value.fields, ["pop", "households"], "a chart kept a chart keeps its fields");
  assert.deepEqual(AU.retypeMedia({ ...chart, title: "T" }, "image"), { type: "image", title: "T", value: { sourceURL: "", linkURL: "" } });
});

test("what the designer writes is what the pop-up draws, in the same order", () => {
  const attributes = { objectid: 1, name: "Ada", pop: 30, households: 10, photo: "https://example.org/a.jpg" };
  const list = [AU.blank("text"), AU.blank("media"), AU.blank("fields")];
  list[0].text = "<b>{name}</b>";
  list[1].mediaInfos.push(AU.blankMedia("image"));
  list[1].mediaInfos[0].value.sourceURL = "{photo}";
  list[1].mediaInfos.push(AU.blankMedia("columnchart"));
  AU.toggleChartField(list[1].mediaInfos[1], "pop", true);
  AU.toggleField(list[2], "households", true, "Households");
  AU.move(list, 2, -2);
  assert.deepEqual(AU.problems(list, facts), []);
  const popupInfo = { popupElements: list.map(AU.clean) };
  const html = PE.render(popupInfo, {
    attributes,
    value: n => String(attributes[n] ?? "—"),
    raw: n => attributes[n] ?? null,
    number: n => Number(attributes[n]),
    label: n => n,
    formatNumber: n => String(n),
  });
  const order = [...html.matchAll(/data-pe-index="(\d)"/g)].map(m => m[1]);
  assert.deepEqual(order, ["0", "1", "2"]);
  assert.ok(html.indexOf("Households") < html.indexOf("<b>Ada</b>"), "the moved fields element is drawn first");
  assert.match(html, /src="https:\/\/example\.org\/a\.jpg"/);
  assert.match(html, /<caption>Column chart<\/caption>/);
});

test("an Arcade element the designer writes is evaluated by the pop-up profile as an element", () => {
  const element = AU.clean({ type: "expression", expressionInfo: { title: "Size", expression: "return { type: 'text', text: 'Pop ' + $feature.pop };" } });
  const popupInfo = { popupElements: [element] };
  const result = PA.evaluate(PA.compile(popupInfo), { attributes: { pop: 30 }, fields: [{ name: "pop", type: "esriFieldTypeInteger" }] });
  assert.deepEqual(PA.elementValue(result.values.get(PA.elementKey(0))), { type: "text", text: "Pop 30" });
});
