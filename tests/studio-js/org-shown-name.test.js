// The default organization's seed name, "Default", is shown as "Main organization" until its administrator names it
// (owner, 2026-12-13): in the bar, the window's title, the sign-in card and System › Organizations alike, because they
// all read the name through console.js's orgShownName.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const source = fs.readFileSync(
  path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "console.js"), "utf8").replace(/\r\n/g, "\n");
const start = source.indexOf("function orgShownName(org) {");
const end = source.indexOf("\n}\n", start);
assert.ok(start > 0 && end > start, "console.js defines orgShownName");
const body = source.slice(start, end + 2);

function load(i18n) {
  const sandbox = i18n ? { GraticulaI18n: i18n } : {};
  vm.createContext(sandbox);
  vm.runInContext(`${body}\nthis.orgShownName = orgShownName;`, sandbox);
  return sandbox.orgShownName;
}

test("the seeded default organization reads as the main organization", () => {
  const shown = load();
  assert.equal(shown({ key: "default", name: "Default" }), "Main organization");
  assert.equal(shown({ key: "default", isDefault: true, name: "Default" }), "Main organization");
  assert.equal(shown({ key: "default" }), "Main organization");
});

test("it is translated itself, because a sentence carries it as a value", () => {
  const shown = load({ t: word => (word === "Main organization" ? "Ana kuruluş" : word) });
  assert.equal(shown({ key: "default", name: "Default" }), "Ana kuruluş");
});

test("a name somebody chose is shown as they wrote it", () => {
  const shown = load({ t: () => "never" });
  assert.equal(shown({ key: "default", name: "Belediye" }), "Belediye");
  // Another organization called "Default" chose that name; only the seed is replaced.
  assert.equal(shown({ key: "partner", name: "Default", isDefault: false }), "Default");
  assert.equal(shown({ key: "partner" }), "partner");
  assert.equal(shown(null), "");
});
