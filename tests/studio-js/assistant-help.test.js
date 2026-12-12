"use strict";
// The small helpers' pure parts (ADR-348 §4): what a helper sends, and how its answer is made safe for the screen.
// Run: node --test tests/studio-js/assistant-help.test.js

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const H = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "assistant-help.js"));

test("a helper's request carries the place and the words, and the screen only when it has something", () => {
  assert.deepEqual(H.asstHelpBody("arcade", "  round it  ", {}), { place: "arcade", request: "round it" });
  assert.deepEqual(H.asstHelpBody("filter", "big ones", { fields: ["POP"] }), { place: "filter", request: "big ones", context: { fields: ["POP"] } });
  assert.deepEqual(H.asstHelpBody("details", null, null), { place: "details", request: "" });
});

test("a name is an identifier, Turkish letters folded, and never starts with a digit", () => {
  assert.equal(H.asstHelpName("Işık şiddeti", "x"), "Isik_siddeti");
  assert.equal(H.asstHelpName("Ağaç türü!", "x"), "Agac_turu");
  assert.equal(H.asstHelpName("2026 sayım", "x"), "q_2026_sayim");
  assert.equal(H.asstHelpName("!!!", "question"), "question");
});

test("the form helper's questions: known types only, names unique against the form and each other, choices kept", () => {
  const { questions, skipped } = H.asstHelpQuestions([
    { type: "select_one", name: "tur", label: "Tür", choices: [{ name: "a", label: "A" }, { label: "A" }] },
    { type: "calculate", label: "Not offered" },
    { type: "text", label: "" },
    { type: "select_multiple", name: "empty", label: "No choices", choices: [] },
    { type: "text", name: "tur", label: "Tür 2", required: true, hint: " why " },
  ], ["TUR"]);
  assert.equal(skipped, 3);
  assert.deepEqual(questions, [
    { type: "select_one", name: "tur_2", label: "Tür", choices: [{ name: "a", label: "A" }, { name: "A_2", label: "A" }] },
    { type: "text", name: "tur_3", label: "Tür 2", hint: "why", required: true },
  ]);
  assert.deepEqual(H.asstHelpQuestions({ not: "an array" }, []), { questions: [], skipped: 0 });
});

test("the details helper's description becomes the plain text the boxes show", () => {
  assert.equal(H.asstHelpPlain("<p>Roads &amp; paths</p><ul><li>one</li><li>two</li></ul><p>Last<br>line</p>"),
    "Roads & paths\n\n- one\n- two\n\nLast\nline");
  assert.equal(H.asstHelpPlain(""), "");
});

test("the details helper's answer fills only what it has, tags joined and without commas of their own", () => {
  assert.deepEqual(H.asstHelpDetails({ json: { title: " Roads ", snippet: "x".repeat(300), tags: ["a,b", "a,b", "c", ""], description: "<p>d</p>" } }),
    { title: "Roads", snippet: "x".repeat(250), description: "d", tags: "a b, c" });
  assert.deepEqual(H.asstHelpDetails({ json: [1, 2] }), {});
  assert.deepEqual(H.asstHelpDetails({ json: { title: 5, tags: "not a list" } }), {});
});

test("the status line counts the questions added and says when the answer was cut off", () => {
  assert.equal(H.asstHelpDoneWords("form", { json: [{}] }), "1 question added. Check them before you save.");
  assert.equal(H.asstHelpDoneWords("arcade", { truncated: true }), "Written. Check it before you save. It was cut off at its length limit.");
});
