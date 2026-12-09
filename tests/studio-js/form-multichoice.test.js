// A form's multiple-choice input in Studio's editing card (D-477, ADR-313 §5.3): when it can be drawn as checkboxes,
// how a stored value splits and joins, and the fewest and most choices it allows.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const M = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "form-multichoice.js"));

const field = { name: "needs", type: "esriFieldTypeString", alias: "Needs", nullable: true, length: 100 };
const input = { type: "multiple-choice", choices: [
  { label: "Paint", value: "paint-needed" }, { label: "Grease", value: "grease-needed" }, { label: "Bolts", value: "bolts" }] };

test("drawn as checkboxes only for a text field whose choices can be stored", () => {
  assert.equal(M.mcUsable(input, field), true);
  assert.equal(M.mcUsable(input, { ...field, type: "esriFieldTypeInteger" }), false);
  assert.equal(M.mcUsable({ type: "multiple-choice", choices: [] }, field), false);
  assert.equal(M.mcUsable({ ...input, choices: [{ label: "A,B", value: "a,b" }] }, field), false, "a value holding the delimiter");
  assert.equal(M.mcUsable({ ...input, choices: [{ label: "A,B", value: "a,b" }], choiceDelimiter: ";" }, field), true);
  assert.equal(M.mcUsable({ type: "text-box" }, field), false);
});

test("a stored value splits into chosen values and kept ones, and joins back in the choices' order", () => {
  assert.deepEqual(M.mcSplit(input, "bolts, paint-needed,old-thing"), { chosen: ["bolts", "paint-needed"], extra: ["old-thing"] });
  assert.deepEqual(M.mcSplit(input, null), { chosen: [], extra: [] });
  assert.equal(M.mcJoin(input, ["bolts", "paint-needed"]), "paint-needed,bolts");
  assert.equal(M.mcJoin(input, ["bolts"], ["old-thing"]), "bolts,old-thing");
  assert.equal(M.mcJoin(input, []), null);
  assert.equal(M.mcJoin({ ...input, choiceDelimiter: "|" }, ["grease-needed", "paint-needed"]), "paint-needed|grease-needed");
});

test("the rule is worded as it is enforced, and Select all is offered only when every choice may be chosen (UX review M2, M3)", () => {
  const bounded = { ...input, minimumChoices: 1, maximumChoices: 2 };
  assert.equal(M.mcRule(bounded, { ...field, nullable: false }), "Choose 1 or 2.");
  assert.equal(M.mcRule(bounded, field), "Optional. If you answer, choose 1 or 2.");
  assert.equal(M.mcRule({ ...input, minimumChoices: 1, maximumChoices: 3 }, { ...field, nullable: false }), "Choose 1 to 3.");
  assert.equal(M.mcRule({ ...input, maximumChoices: 2 }, field), "Choose up to 2.");
  assert.equal(M.mcRule({ ...input, minimumChoices: 2, maximumChoices: 2 }, { ...field, nullable: false }), "Choose 2.");
  assert.equal(M.mcRule(input, field), "");
  assert.equal(M.mcOffersAll({ ...input, includeSelectAllChoices: true }, field), true);
  assert.equal(M.mcOffersAll({ ...input, includeSelectAllChoices: true, maximumChoices: 2 }, field), false, "three choices, two allowed");
  assert.equal(M.mcOffersAll(input, field), false, "not asked for");
});

test("the fewest and most choices, with the specification's defaults", () => {
  assert.deepEqual(M.mcBounds(input, field), { least: 0, most: null });
  assert.deepEqual(M.mcBounds(input, { ...field, nullable: false }), { least: 1, most: null });
  assert.deepEqual(M.mcBounds({ ...input, minimumChoices: 2, maximumChoices: 2 }, field), { least: 2, most: 2 });
  const bounded = { ...input, minimumChoices: 2, maximumChoices: 2 };
  assert.equal(M.mcProblem(bounded, field, 1), "Needs: choose at least 2.");
  assert.equal(M.mcProblem(bounded, field, 3), "Needs: choose at most 2.");
  assert.equal(M.mcProblem(bounded, field, 2), "");
  assert.equal(M.mcProblem(bounded, field, 0), "", "an empty answer on a nullable field is the required check's question");
  assert.equal(M.mcProblem(input, { ...field, nullable: false }, 0, "What it needs"), "What it needs: choose at least 1.");
});
