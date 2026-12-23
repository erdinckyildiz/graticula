// ADR-361 §5.35 step 45: an element of a FLOW (scrolling) page, how wide and tall it is, where a floating one stays,
// and how one arrives as it is scrolled into sight.
// Shapes as docs/research/web-experience-format.md describes them, written by hand; no value is copied from a portal item.
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const X = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "experience-core.js"));

test("an element with no width is the page's width, as tall as its content but no shorter than its box", () => {
  const s = X.flowItemStyle({ bbox: { height: "320px" }, setting: {} });
  assert.equal(s.width, "100%");
  assert.equal(s.height, "auto");
  assert.equal(s.minHeight, "320px");
});

test("a width in percent is kept, and a fixed height is the box's height", () => {
  const s = X.flowItemStyle({ bbox: { height: "200px" }, setting: { width: "90%", heightMode: "fixed" } });
  assert.equal(s.width, "90%");
  assert.equal(s.height, "200px");
  assert.equal(s.minHeight, null);
});

test("a height in percent is not used as a least height", () => {
  assert.equal(X.flowItemStyle({ bbox: { height: "50%" }, setting: {} }).minHeight, null);
});

test("an element that does not float has no float place", () => {
  assert.equal(X.flowFloat({ setting: {} }), null);
  assert.equal(X.flowFloat({ setting: { isFloating: false, floatingArea: 3 } }), null);
});

test("the nine areas are read across and down from the top left, moved inward by the offsets", () => {
  const tl = X.flowFloat({ setting: { isFloating: true, floatingArea: 1, offsetX: 10, offsetY: 20 } });
  assert.equal(tl.left, "10px"); assert.equal(tl.top, "20px"); assert.equal(tl.transform, "");
  const br = X.flowFloat({ setting: { isFloating: true, floatingArea: 9, offsetX: 5, offsetY: 6 } });
  assert.equal(br.right, "5px"); assert.equal(br.bottom, "6px"); assert.equal(br.left, "auto");
  const mid = X.flowFloat({ setting: { isFloating: true, floatingArea: 5 } });
  assert.equal(mid.left, "calc(50% + 0px)"); assert.equal(mid.top, "calc(50% + 0px)");
  assert.equal(mid.transform, "translateX(-50%) translateY(-50%)");
  const tr = X.flowFloat({ setting: { isFloating: true, floatingArea: 3 } });
  assert.equal(tr.right, "0px"); assert.equal(tr.top, "0px");
});

test("an area out of range is held to the nine", () => {
  assert.equal(X.flowFloat({ setting: { isFloating: true, floatingArea: 40 } }).bottom, "0px");
  assert.equal(X.flowFloat({ setting: { isFloating: true, floatingArea: "x" } }).top, "0px");
});

test("the scroll-in effects are named, and an unknown one is none", () => {
  const fx = type => X.flowScrollIn({ setting: { effect: { SCROLL_IN: { type } } } });
  assert.equal(fx("FADE_IN"), "fade");
  assert.equal(fx("FLOAT_IN"), "float");
  assert.equal(fx("FLY_IN"), "fly");
  assert.equal(fx("ZOOM_IN"), "zoom");
  assert.equal(fx("WIPE_IN"), "wipe");
  assert.equal(fx("SPIN"), "");
  assert.equal(X.flowScrollIn({}), "");
});
