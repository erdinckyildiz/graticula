// The map viewer's table edits by the layer's form (D-478, ADR-313 §6): which cells the form keeps out of the controls,
// and a changed row checked as the card checks it — a visible required field left empty, and the values it calculates.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const W = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const FI = require(path.join(W, "form-info.js"));
const T = require(path.join(W, "webmap-table-form.js"));

const fields = [
  { name: "objectid", type: "esriFieldTypeOID", editable: false, nullable: false },
  { name: "label", type: "esriFieldTypeString", alias: "Label", nullable: true, editable: true, length: 50 },
  { name: "reading", type: "esriFieldTypeInteger", alias: "Reading", nullable: true, editable: true },
  { name: "doubled", type: "esriFieldTypeInteger", alias: "Doubled", nullable: true, editable: true },
  { name: "note", type: "esriFieldTypeString", alias: "Note", nullable: true, editable: true, length: 50 },
];
const form = FI.compile({
  formElements: [
    { type: "field", fieldName: "label", requiredExpression: "high" },
    { type: "field", fieldName: "reading" },
    { type: "field", fieldName: "doubled", editableExpression: "expr/system/false", valueExpression: "double" },
    { type: "field", fieldName: "note", editableExpression: "locked" },
  ],
  expressionInfos: [
    { name: "high", expression: "$feature.reading > 5" },
    { name: "double", expression: "$feature.reading * 2" },
    { name: "locked", expression: "$feature.reading != 0" },
    { name: "expr/system/false", expression: "false" },
  ],
});
const info = { objectIdField: "objectid", fields };

test("a calculated field, and one the form makes read-only for this row, are out of the table's controls", () => {
  const locked = T.tfLocked(T.tfEvaluate(form, fields, { objectid: 1, reading: 0 }, null, info));
  assert.ok(locked.has("doubled"));
  assert.ok(locked.has("note"), "read-only while reading is 0");
  assert.ok(!locked.has("label"));
  const other = T.tfLocked(T.tfEvaluate(form, fields, { objectid: 2, reading: 3 }, null, info));
  assert.ok(!other.has("note"), "editable for another row");
  assert.ok(other.has("doubled"));
  assert.equal(other.get("doubled").reason, "calculated");
  assert.equal(locked.get("note").reason, "read-only");
  assert.equal(T.tfLockWords(locked.get("doubled")), "Calculated by this layer's form.");
  assert.equal(T.tfColumnTag([locked, other], "doubled"), "calculated", "calculated in every row");
  assert.equal(T.tfColumnTag([locked, other], "note"), "", "read-only in one row only");
});

test("a multiple-choice question is answered in the card, not typed into a cell (UX review M1)", () => {
  const choice = FI.compile({ formElements: [{ type: "field", fieldName: "label", label: "What it needs", requiredExpression: "yes",
    inputType: { type: "multiple-choice", choices: [{ label: "Paint", value: "paint" }], maximumChoices: 1 } }],
    expressionInfos: [{ name: "yes", expression: "true" }] });
  const lock = T.tfLocked(T.tfEvaluate(choice, fields, { objectid: 1, label: "paint" }, null, info)).get("label");
  assert.equal(lock.reason, "card");
  assert.equal(T.tfLockWords(lock), "Answer What it needs in the feature card. Required.");
  assert.equal(T.tfColumnTag([new Map([["label", lock]])], "label"), "in the card");
});

test("a changed row: what the form calculates goes with it, and a visible required field left empty refuses it", () => {
  const before = { objectid: 1, label: null, reading: 2, doubled: 4, note: null };
  const fine = T.tfCheck(form, fields, before, { reading: 3 }, info);
  assert.deepEqual(fine.empty, []);
  assert.deepEqual(fine.calculated, { doubled: 6 });

  const refused = T.tfCheck(form, fields, before, { reading: 9 }, info);
  assert.deepEqual(refused.empty, ["label"]);
  assert.equal(T.tfRequiredSentence(["Label"], "feature 1"), "Enter Label for feature 1 to save.");
  assert.equal(T.tfRequiredSentence(["Label", "Reading", "Note"], "Station 1"), "Enter Label, Reading and Note for Station 1 to save.");

  const typed = T.tfCheck(form, fields, before, { reading: 9, label: "high" }, info);
  assert.deepEqual(typed.empty, []);
  assert.deepEqual(typed.calculated, { doubled: 18 });
});

test("a value the form would calculate to what the row holds is not sent again", () => {
  const before = { objectid: 1, label: "x", reading: 2, doubled: 4, note: null };
  assert.deepEqual(T.tfCheck(form, fields, before, { label: "y" }, info).calculated, {});
});
