// ADR-361 §5.35 step 46: a card's look in one state, and how it turns to its pointed-at face.
// Shapes as docs/research/web-experience-format.md §5.7 describes them, written by hand; no value is copied from a portal item.
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const X = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "experience-core.js"));

const look = bs => ({ enable: true, backgroundStyle: bs });

test("a card with nothing set has no look of its own", () => {
  assert.deepEqual(X.cardLook(undefined, "i"), {});
  assert.deepEqual(X.cardLook(look({}), "i"), {});
});

test("a border, also as the presets' border.border, and none where its width is nought", () => {
  assert.deepEqual(X.cardLook(look({ border: { type: "dashed", color: "#123456", width: "2px" } }), "i").border, { width: "2px", type: "dashed", color: "#123456" });
  assert.deepEqual(X.cardLook(look({ border: { border: { type: "solid", color: "#000000", width: "1px" } } }), "i").border, { width: "1px", type: "solid", color: "#000000" });
  assert.equal(X.cardLook(look({ border: { type: "solid", color: "#000", width: "0px" } }), "i").border, undefined);
});

test("a picture from the item's resources, placed as its fill type says", () => {
  const bg = (fillType, url) => look({ background: { color: "", fillType, image: { url } } });
  const p = X.cardLook(bg("fill", "${appResourceUrl}/images/w/a.png"), "abc").picture;
  assert.equal(p.url, "/sharing/rest/content/items/abc/resources/images/w/a.png");
  assert.equal(p.size, "cover");
  assert.equal(X.cardLook(bg("fit", "/x.png"), "i").picture.size, "contain");
  assert.equal(X.cardLook(bg("center", "/x.png"), "i").picture.size, "auto");
  assert.equal(X.cardLook(bg("stretch", "/x.png"), "i").picture.size, "100% 100%");
  assert.equal(X.cardLook(bg("fit", ""), "i").picture, undefined);
});

test("its colour, text colour, corners and shadow", () => {
  const l = X.cardLook(look({ background: { color: "#f9f9f9" }, textColor: "#222222", borderRadius: { number: [8, 8, 8, 8], unit: "px" },
    boxShadow: { offsetX: "0", offsetY: "5px", blur: "10px", spread: "0", color: "var(--dark-200)" } }), "i");
  assert.equal(l.color, "#f9f9f9");
  assert.equal(l.ink, "#222222");
  assert.equal(l.radius, "8px 8px 8px 8px");
  assert.equal(l.shadow.y, "5px");
  assert.equal(l.shadow.color, "var(--dark-200)");
});

test("corners written as nothing are not corners of nought", () => {
  assert.equal(X.cardLook(look({ borderRadius: { number: [null, null, null, null], unit: "px" } }), "i").radius, undefined);
});

test("a shadow with no colour is none", () => {
  assert.equal(X.cardLook(look({ boxShadow: { offsetX: "0px", offsetY: "0px", blur: "0px", spread: "0px", color: "" } }), "i").shadow, undefined);
});

test("the transitions to the pointed-at face, and none", () => {
  const tr = (type, direction) => X.cardTransition({ transitionInfo: { transition: { type, direction }, oneByOneEffect: null } });
  assert.deepEqual(tr("FADE", "H"), { type: "fade", down: false });
  assert.deepEqual(tr("COVER", "V"), { type: "cover", down: true });
  assert.deepEqual(tr("CUBE"), { type: "cube", down: false });
  assert.equal(tr("None", "H"), null);
  assert.equal(X.cardTransition({}), null);
});
