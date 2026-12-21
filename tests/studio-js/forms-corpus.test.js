// ADR-363 condition 1: the web form's evaluator against the expression corpus the Android app's is also held to
// (tests/forms-corpus/expressions.json; the app's half is clients/android-forms/.../CorpusTest.kt). The two cannot
// disagree unseen while both read one file. Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const root = path.join(__dirname, "..", "..");
const source = fs.readFileSync(path.join(root, "src", "Graticula.Host", "wwwroot", "forms", "xlsform-eval.js"), "utf8");
const sandbox = { window: {} };
vm.runInNewContext(source, sandbox);
const X = sandbox.window.GraticulaXlsform;
const corpus = JSON.parse(fs.readFileSync(path.join(root, "tests", "forms-corpus", "expressions.json"), "utf8"));

test("the corpus is not empty", () => assert.ok(corpus.cases.length > 100));

for (const c of corpus.cases) {
  test(`${c.expr} ${c.values ? JSON.stringify(c.values) : ""}${c.current !== undefined ? " . = " + JSON.stringify(c.current) : ""}`, () => {
    const values = c.values || {};
    const context = {
      timezoneOffset: 0,
      value: name => (name in values ? values[name] : ""),
      current: c.current !== undefined ? c.current : "",
    };
    assert.equal(X.evaluateString(c.expr, context), c.expect);
  });
}
