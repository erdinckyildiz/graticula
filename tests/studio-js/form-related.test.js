// A form's dynamic-choice input and relationship element (D-477):
// developers.arcgis.com/web-map-specification/objects/formDynamicChoiceInput/ and .../formRelationshipElement/.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const W = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const F = require(path.join(W, "form-info.js"));
const R = require(path.join(W, "form-related.js"));

const fields = [
  { name: "kind", type: "esriFieldTypeString", length: 20, nullable: true },
  { name: "size", type: "esriFieldTypeInteger", nullable: false },
];

const formOf = (expression, inputType = {}) => ({
  formElements: [
    { type: "field", fieldName: "kind", inputType: { type: "dynamic-choice", choiceExpression: "expr/choices", ...inputType } },
    { type: "field", fieldName: "size", inputType: { type: "text-box" } },
  ],
  expressionInfos: [{ name: "expr/choices", expression, returnType: "dictionary" }, { name: "expr/unused", expression: "1" }],
});

test("a dynamic-choice input's expression is kept by prune and counted as used", () => {
  const form = F.prune(formOf("return { choices: [] }"));
  assert.deepEqual(form.expressionInfos.map(e => e.name), ["expr/choices"]);
  assert.deepEqual(F.elementNames(form.formElements[0]), ["expr/choices"]);
});

test("the choices are what the expression answers, read as the field's type, and follow the form's values", () => {
  const form = formOf("if ($feature.size > 10) { return { choices: [{ name: 'Big tree', code: 'big' }, { code: 'huge' }, { name: 'dup', code: 'big' }] } }"
    + " return { choices: [{ name: 'Small', code: 'small' }, { name: 'No code' }] }");
  let result = F.evaluate(form, { fields, values: { kind: null, size: 20 } });
  assert.deepEqual(result.byField.get("kind").choices, [{ code: "big", name: "Big tree" }, { code: "huge", name: "huge" }]);
  result = F.evaluate(form, { fields, values: { kind: null, size: 2 } });
  assert.deepEqual(result.byField.get("kind").choices, [{ code: "small", name: "Small" }]);
  assert.equal(result.errors.length, 0);
});

test("an answer that is not a choices dictionary is the field's error, and the form still evaluates", () => {
  const result = F.evaluate(formOf("return 'big'"), { fields, values: { kind: "big", size: 1 } });
  assert.match(result.byField.get("kind").errors.choiceExpression, /not a dictionary with a 'choices' array/);
  assert.equal(result.byField.get("kind").choices, undefined);
  const numbers = F.dynamicChoices(F.evaluate(formOf("return { choices: [] }"), { fields, values: {} }) && new (require(path.join(W, "arcade.js")).ArcDict)({
    choices: [new (require(path.join(W, "arcade.js")).ArcDict)({ code: "x" })] }), fields[1]);
  assert.match(numbers.problem, /None of the 1 choices/);
});

test("the select offers no value as the input says, the choices, and a stored value they do not hold", () => {
  const state = { field: fields[0], element: { inputType: { type: "dynamic-choice", noValueOptionLabel: "Not set" } },
    choices: [{ code: "big", name: "Big" }] };
  assert.deepEqual(R.wmdcOptions(state, "odd"), [["", "Not set"], ["big", "Big"], ["odd", "odd (not one of the choices)"]]);
  assert.deepEqual(R.wmdcOptions({ ...state, element: { inputType: { showNoValueOption: false } } }, "big"), [["big", "Big"]]);
  // Before the choices arrive, the stored value is the only one, said as itself.
  assert.deepEqual(R.wmdcOptions({ ...state, choices: undefined, element: { inputType: { showNoValueOption: false } } }, "odd"), [["odd", "odd"]]);
});

test("a related record is named by the table's display field, else its first value", () => {
  assert.equal(R.wmrlName({ attributes: { objectid: 4, name: "Pump" } }, { displayField: "name" }), "Pump");
  assert.equal(R.wmrlName({ attributes: { objectid: 4, name: null } }, { displayField: null }), "4");
  assert.equal(R.wmrlName({ attributes: { name: "" } }, { displayField: "name" }), "(no name)");
});

const FA = require(path.join(W, "form-attachments.js"));

test("a new attachment is named by the element's filename expression, its extension kept, with no path in it", () => {
  const element = { useOriginalFilename: false, attachmentKeyword: "photo", filenameExpression: "expr/name" };
  assert.equal(FA.fileName(element, "IMG_1.JPG", new Date(2026, 11, 10, 9, 5, 7), "Site 0 front"), "Site 0 front.JPG");
  assert.equal(FA.fileName(element, "a.png", new Date(2026, 11, 10, 9, 5, 7), "../x/y.jpeg"), ".._x_y.jpeg");
  // No answer: the keyword and the time, as before.
  assert.equal(FA.fileName(element, "a.png", new Date(2026, 11, 10, 9, 5, 7), null), "photo-20261210-090507.png");
  // The original name is kept unless the element says not to.
  assert.equal(FA.fileName({ filenameExpression: "expr/name" }, "a.png", new Date(), "other"), "a.png");
});

test("an image's largest side follows the image input's maxImageSize", () => {
  assert.equal(FA.imageLimit({ inputType: { type: "image", inputMethod: "any", maxImageSize: 1280 } }), 1280);
  assert.equal(FA.imageLimit({ inputType: { type: "attachment", inputTypes: [{ type: "video" }, { type: "image", maxImageSize: 800 }] } }), 800);
  assert.equal(FA.imageLimit({ inputType: { type: "attachment" } }), null);
  assert.deepEqual(FA.scaled(4000, 3000, 1280), { width: 1280, height: 960 });
  assert.deepEqual(FA.scaled(900, 1600, 800), { width: 450, height: 800 });
  assert.equal(FA.scaled(640, 480, 1280), null);
});

test("a dynamic choice's value is stale only when the answered choices no longer hold it", () => {
  const choices = [{ name: "Low", code: 1 }, { name: "High", code: 3 }];
  assert.equal(R.wmdcStale({ choices }, "3"), false);
  assert.equal(R.wmdcStale({ choices }, "2"), true);
  assert.equal(R.wmdcStale({ choices }, ""), false, "no value is never stale");
  assert.equal(R.wmdcStale({ choices: null }, "2"), false, "nothing is stale before the choices are answered");
  assert.equal(R.wmdcStale({ choices, choicesPending: true }, "2"), false);
  assert.equal(R.wmdcStale({ choices, visible: false }, "2"), false, "a hidden field is not refused");
  assert.equal(R.wmdcStaleSentence("2"), "2 is no longer a choice here. Choose another.");
});

test("the relationships a form does not hold yet are found in its groups too", () => {
  const relations = [{ id: 0 }, { id: 1 }, { id: 2 }];
  const form = { formElements: [{ type: "relationship", relationshipId: 0 },
    { type: "group", formElements: [{ type: "relationship", relationshipId: "2" }] }] };
  assert.deepEqual(R.wmrlFree(form, relations).map(r => r.id), [1]);
  form.formElements.push({ type: "relationship", relationshipId: 1 });
  assert.deepEqual(R.wmrlFree(form, relations), []);
});
