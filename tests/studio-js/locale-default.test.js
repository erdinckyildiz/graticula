// An organization's default language and number format (ADR-351): what i18n.js does with org-locale.js's values,
// and what Organization › Settings › General sends. Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const wwwroot = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const source = fs.readFileSync(path.join(wwwroot, "i18n.js"), "utf8");

/** i18n.js run in a page of its own: an English browser, what this browser kept, and the organization's defaults. */
function page(org, kept = {}) {
  const store = new Map(Object.entries(kept));
  const sandbox = {
    navigator: { languages: ["en-US"], language: "en-US" },
    localStorage: { getItem: k => (store.has(k) ? store.get(k) : null), setItem: (k, v) => store.set(k, v), removeItem: k => store.delete(k) },
    GraticulaOrgLocale: org,
    // Enough of a page for i18n.js to set the number style; English loads no words, so nothing is written to it.
    document: {
      readyState: "complete",
      documentElement: { setAttribute() {} },
      querySelectorAll: () => [],
      addEventListener() {},
    },
  };
  sandbox.window = sandbox;
  vm.createContext(sandbox);
  vm.runInContext(source, sandbox);
  return sandbox;
}

test("with no default and nothing kept, an English browser writes numbers as before", () => {
  const p = page(undefined);
  assert.equal(p.GraticulaI18n.lang, "en");
  assert.deepEqual({ ...p.GraticulaI18n.organization }, { language: null, numbers: null });
  assert.equal(vm.runInContext("(1234.5).toLocaleString('en-US')", p), "1,234.5");
});

test("the organization's number style is used when the reader kept none", () => {
  const p = page({ language: null, numbers: "dot" });
  assert.equal(p.GraticulaI18n.numberStyle(), "auto");
  assert.equal(vm.runInContext("(1234.5).toLocaleString()", p), "1.234,5");
});

test("the reader's own number style comes before the organization's", () => {
  const p = page({ language: null, numbers: "dot" }, { "graticula-numbers": "comma" });
  assert.equal(vm.runInContext("(1234.5).toLocaleString()", p), "1,234.5");
});

test("a default that is not one of the choices is ignored", () => {
  const p = page({ language: "fr", numbers: "1.234,5" });
  assert.deepEqual({ ...p.GraticulaI18n.organization }, { language: null, numbers: null });
  assert.equal(p.GraticulaI18n.lang, "en");
});

test("the organization's language comes before the one this browser kept (owner, 2026-12-16)", () => {
  // English set by the organization: no words to load, so the page stays in this sandbox.
  const p = page({ language: "en", numbers: null }, { "graticula-lang": "tr" });
  assert.equal(p.GraticulaI18n.lang, "en");
});

test("left to each member, the language this browser kept is used", () => {
  const p = page({ language: null, numbers: null }, { "graticula-lang": "en" });
  assert.equal(p.GraticulaI18n.lang, "en");
});

const L = require(path.join(wwwroot, "locale-settings.js"));

test("Save sends both values, the browser's as auto", () => {
  assert.deepEqual(L.olRequest({ language: "tr", numbers: "" }), { language: "tr", numbers: "auto" });
  assert.equal(L.olDirty({ language: "tr", numbers: "auto" }, { language: "tr", numbers: "auto" }), false);
  assert.equal(L.olDirty({ language: "tr", numbers: "auto" }, { language: "tr", numbers: "dot" }), true);
});
