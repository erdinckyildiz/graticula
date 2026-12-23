// ADR-361 §5.35 step 41: folders, link pages and the menu's two levels. Shapes as docs/research/web-experience-format.md
// describes them, written by hand; no value is copied from an Esri template or a portal item.
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const X = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "experience-core.js"));

const config = () => ({
  pages: {
    home: { id: "home", type: "NORMAL", label: "Home", layout: { LARGE: "l0" }, isDefault: true, isVisible: true },
    f: { id: "f", type: "FOLDER", label: "Topics", isVisible: true },
    p1: { id: "p1", type: "NORMAL", label: "One", layout: { LARGE: "l1" }, isVisible: true },
    p2: { id: "p2", type: "NORMAL", label: "Two", layout: { LARGE: "l2" }, isVisible: false },
    web: { id: "web", type: "LINK", label: "Site", linkUrl: "https://example.org/a", openTarget: "_self", isVisible: true },
  },
  layouts: { l0: { type: "FIXED" }, l1: { type: "FIXED" }, l2: { type: "FIXED" } },
  pageStructure: [{ home: [] }, { f: ["p1", "p2"] }, { web: [] }],
});

test("the page tree has two levels, and pages under an entry are read as ids", () => {
  const m = X.read(config());
  assert.deepEqual(m.pageTree, [{ id: "home", under: [] }, { id: "f", under: ["p1", "p2"] }, { id: "web", under: [] }]);
  assert.deepEqual(m.pageOrder, ["home", "f", "p1", "p2", "web"]);
});

test("the older nested shape is read too, and a page nested deeper is listed under its top-level entry", () => {
  const m = X.read({ pages: { a: { id: "a" }, b: { id: "b" }, c: { id: "c" } }, pageStructure: [{ a: [{ b: [{ c: [] }] }] }] });
  assert.deepEqual(m.pageTree, [{ id: "a", under: ["b", "c"] }]);
});

test("a folder or a link is never the home page, even marked default", () => {
  const c = config();
  c.pages.home.isDefault = false;
  c.pages.f.isDefault = true;
  assert.equal(X.read(c).home, "home");
});

test("an address naming a folder shows its first page; one naming a link or nothing shows home", () => {
  const m = X.read(config());
  assert.equal(X.shownPage(m, "f"), "p1");
  assert.equal(X.shownPage(m, "p1"), "p1");
  assert.equal(X.shownPage(m, "web"), "home");
  assert.equal(X.shownPage(m, "nope"), "home");
});

test("a link's address is a web address or mail; # and other schemes are no link", () => {
  assert.equal(X.linkAddress({ linkUrl: "https://example.org/a" }), "https://example.org/a");
  assert.equal(X.linkAddress({ linkUrl: "mailto: someone@example.org" }), "mailto:someone@example.org");
  assert.equal(X.linkAddress({ linkUrl: "#" }), null);
  assert.equal(X.linkAddress({ linkUrl: "javascript:alert(1)" }), null);
  assert.equal(X.opensNewTab({ openTarget: "_self" }), false);
  assert.equal(X.opensNewTab({}), true);
});

test("the menu leaves out the hidden, and a folder with nothing left under it", () => {
  const c = config();
  assert.deepEqual(X.menuTree(X.read(c)), [{ id: "home", under: [] }, { id: "f", under: ["p1"] }, { id: "web", under: [] }]);
  c.pages.p1.isVisible = false;
  assert.deepEqual(X.menuTree(X.read(c)).map(n => n.id), ["home", "web"]);
  assert.equal(X.parentPage(X.read(config()), "p1"), "f");
  assert.equal(X.parentPage(X.read(config()), "home"), null);
});

test("a folder and a link are added last, with the keys the corpus's carry", () => {
  const c = config();
  const f = X.addFolder(c, "More");
  const l = X.addLinkPage(c, "Out");
  assert.equal(c.pages[f].type, "FOLDER");
  assert.equal(c.pages[f].layout, undefined);
  assert.equal(c.pages[l].openTarget, "_blank");
  assert.deepEqual(X.read(c).pageTree.slice(-2).map(n => n.id), [f, l]);
});

test("a page goes under a folder, back to the top, and moves among those beside it", () => {
  const c = config();
  assert.equal(X.placePage(c, "home", "f"), true);
  assert.deepEqual(c.pageStructure, [{ f: ["p1", "p2", "home"] }, { web: [] }]);
  assert.equal(X.movePage(c, "home", -1), true);
  assert.deepEqual(X.read(c).pageTree[0].under, ["p1", "home", "p2"]);
  assert.equal(X.placePage(c, "home", null), true);
  assert.deepEqual(X.read(c).pageTree.map(n => n.id), ["f", "web", "home"]);
  assert.equal(X.movePage(c, "f", -1), false);
  assert.equal(X.movePage(c, "home", -1), true);
  assert.deepEqual(X.read(c).pageTree.map(n => n.id), ["f", "home", "web"]);
});

test("a page with pages under it stays at the top, and nothing goes under a link or itself", () => {
  const c = config();
  assert.equal(X.placePage(c, "f", "home"), false);
  assert.equal(X.placePage(c, "p1", "web"), false);
  assert.equal(X.placePage(c, "home", "home"), false);
});

test("taking a folder out moves its pages up to where it was", () => {
  const c = config();
  X.unlistPage(c, "f");
  delete c.pages.f;
  assert.deepEqual(X.read(c).pageTree.map(n => n.id), ["home", "p1", "p2", "web"]);
});
