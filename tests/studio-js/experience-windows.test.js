// ADR-361 §5.35 step 42: where a fixed window sits, what it asks before it closes, and its background picture. Shapes
// as docs/research/web-experience-format.md §3.1 describes them, written by hand; no value is copied from a portal item.
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const X = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "experience-core.js"));

const win = (large, more = {}) => ({ id: "dialog_0", label: "W", mode: "FIXED", sizeMode: { LARGE: large }, ...more });

test("the nine places, and the older five names read as theirs", () => {
  assert.equal(X.DIALOG_PLACES.length, 9);
  assert.equal(X.dialogPlace("TOP_RIGHT"), "TOP_RIGHT");
  assert.equal(X.dialogPlace("CENTER"), "MIDDLE_CENTER");
  assert.equal(X.dialogPlace("LEFT"), "MIDDLE_LEFT");
  assert.equal(X.dialogPlace("BOTTOM"), "BOTTOM_CENTER");
  assert.equal(X.dialogPlace(null), "MIDDLE_CENTER");
  assert.equal(X.dialogPlace("SIDEWAYS"), "MIDDLE_CENTER");
});

test("a centred window is centred on both axes, moved by its offsets", () => {
  const p = X.dialogPlacement(win({ width: "400px", height: "300px", position: "MIDDLE_CENTER", offsetX: 20, offsetY: -10 }), "LARGE");
  assert.equal(p.left, "calc(50% + 20px)");
  assert.equal(p.top, "calc(50% + -10px)");
  assert.equal(p.right, "auto");
  assert.equal(p.transform, "translateX(-50%) translateY(-50%)");
  assert.equal(p.width, "400px");
  assert.equal(p.height, "300px");
});

test("a corner window keeps its edge, and a negative offset moves it left and up", () => {
  const br = X.dialogPlacement(win({ position: "BOTTOM_RIGHT", offsetX: -16, offsetY: -24 }), "LARGE");
  assert.equal(br.right, "16px");
  assert.equal(br.bottom, "24px");
  assert.equal(br.left, "auto");
  assert.equal(br.top, "auto");
  assert.equal(br.transform, "");
  const tl = X.dialogPlacement(win({ position: "TOP_LEFT", offsetX: 8, offsetY: 12 }), "LARGE");
  assert.equal(tl.left, "8px");
  assert.equal(tl.top, "12px");
});

test("a stretched window sits between its margins and has no fixed size on that axis", () => {
  const p = X.dialogPlacement(win({ position: "TOP_CENTER", widthMode: "STRETCH", left: "10px", right: "30px", height: "200px" }), "LARGE");
  assert.equal(p.left, "10px");
  assert.equal(p.right, "30px");
  assert.equal(p.width, "auto");
  assert.equal(p.top, "0px");
  assert.equal(p.transform, "");
});

test("a smaller size without a place of its own takes the larger size's", () => {
  const d = win({ position: "TOP_RIGHT", offsetX: -5 });
  assert.equal(X.dialogPlacement(d, "SMALL").right, "5px");
  d.sizeMode.SMALL = { position: "BOTTOM_LEFT" };
  const s = X.dialogPlacement(d, "SMALL");
  assert.equal(s.left, "0px");
  assert.equal(s.bottom, "0px");
});

test("a window asks nothing unless it has an interaction, and an anchored one never asks", () => {
  assert.equal(X.dialogAsks(win({})), null);
  assert.equal(X.dialogAsks(win({}, { interactionType: "SOMETHING" })), null);
  assert.equal(X.dialogAsks(win({}, { mode: "ANCHORED", interactionType: "BUTTON_INLINE", confirmBeforeClose: true })), null);
});

test("what a window asks: confirmation or Don't show this again, the author's words, the layout", () => {
  const a = X.dialogAsks(win({}, {
    interactionType: "BUTTON_BLOCK", confirmBeforeClose: true, alwaysShowConfirmation: true,
    interactionStyles: { text: "  I accept the terms ", textSize: "13px", buttonText: "Go", buttonTextSize: "16px" },
  }));
  assert.deepEqual(a, { confirm: true, always: true, layout: "BUTTON_BLOCK", text: "I accept the terms", button: "Go" });
  const b = X.dialogAsks(win({}, { interactionType: "NO_BUTTON" }));
  assert.deepEqual(b, { confirm: false, always: false, layout: "NO_BUTTON", text: "", button: "" });
});

test("a window's picture: none without an address, and each fill read as CSS", () => {
  assert.equal(X.dialogPicture(win({}), "item1"), null);
  assert.equal(X.dialogPicture(win({}, { dialogBackground: { color: "#fff" } }), "item1"), null);
  const pic = fill => X.dialogPicture(win({}, { dialogBackground: { fillType: fill, image: { url: "https://example.org/a.png" } } }), "item1");
  assert.equal(pic("fit").size, "contain");
  assert.equal(pic("stretch").size, "100% 100%");
  assert.equal(pic("center").size, "auto");
  assert.equal(pic("tile").repeat, "repeat");
  assert.equal(pic("fill").size, "cover");
  assert.equal(pic(undefined).repeat, "no-repeat");
});
