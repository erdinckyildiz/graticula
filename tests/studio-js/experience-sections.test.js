// ADR-361 §5.35 step 43: a section's first view, its transition and autoplay, a view's look and its own layout per size.
// Shapes as docs/research/web-experience-format.md §3.2 describes them, written by hand; no value is copied from a portal item.
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const X = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "experience-core.js"));

const model = section => ({
  sections: { s: { id: "s", label: "S", views: ["a", "b", "c"], ...section } },
  views: { a: { id: "a", layout: { LARGE: "la" } }, b: { id: "b", layout: { LARGE: "lb" } }, c: { id: "c", layout: { LARGE: "lc" } } },
});

test("a section opens on its defaultView, or its first view where it names none it holds", () => {
  assert.equal(X.sectionStart(model({}), "s"), "a");
  assert.equal(X.sectionStart(model({ defaultView: "b" }), "s"), "b");
  assert.equal(X.sectionStart(model({ defaultView: "gone" }), "s"), "a");
  assert.equal(X.sectionStart(model({}), "nope"), null);
});

test("a transition: the five types, across unless it says V, none for None or one not known", () => {
  assert.deepEqual(X.sectionTransition({ transition: { type: "PUSH" } }), { type: "PUSH", down: false });
  assert.deepEqual(X.sectionTransition({ transition: { type: "CUBE", direction: "V" } }), { type: "CUBE", down: true });
  assert.deepEqual(X.sectionTransition({ transition: { type: "fade", direction: "H" } }), { type: "FADE", down: false });
  assert.equal(X.sectionTransition({ transition: { type: "None" } }), null);
  assert.equal(X.sectionTransition({ transition: { type: "SPIRAL" } }), null);
  assert.equal(X.sectionTransition({}), null);
});

test("autoplay: only when it says so and has two views; five seconds where it names none; loop only when it says", () => {
  assert.equal(X.sectionPlay(model({}), "s"), null);
  assert.equal(X.sectionPlay(model({ autoPlay: false, interval: 3 }), "s"), null);
  assert.deepEqual(X.sectionPlay(model({ autoPlay: true, interval: 3, loop: true }), "s"), { seconds: 3, loop: true });
  assert.deepEqual(X.sectionPlay(model({ autoPlay: true }), "s"), { seconds: 5, loop: false });
  assert.deepEqual(X.sectionPlay(model({ autoPlay: true, interval: 0 }), "s"), { seconds: 5, loop: false });
  const one = model({ autoPlay: true, interval: 2 });
  one.sections.s.views = ["a"];
  assert.equal(X.sectionPlay(one, "s"), null);
});

test("a view's look: its colours and its picture, placed as backgroundPosition says", () => {
  assert.deepEqual(X.viewLook({}, "i"), { color: null, ink: null, picture: null });
  assert.deepEqual(X.viewLook({ backgroundIMage: { url: "" }, backgroundColor: " ", textColor: "" }, "i"), { color: null, ink: null, picture: null });
  const look = X.viewLook({ backgroundColor: "#000", textColor: "#fff", backgroundIMage: { url: "https://example.org/p.jpg" }, backgroundPosition: "fit" }, "i");
  assert.equal(look.color, "#000");
  assert.equal(look.ink, "#fff");
  assert.equal(look.picture.size, "contain");
  assert.equal(X.viewLook({ backgroundIMage: { url: "https://example.org/p.jpg" }, backgroundPosition: "stretch" }, "i").picture.size, "100% 100%");
  assert.equal(X.viewLook({ backgroundIMage: { url: "https://example.org/p.jpg" } }, "i").picture.size, "cover");
});

test("a view's icon is an SVG string or nothing", () => {
  assert.equal(X.viewIcon({ icon: { svg: "<svg viewBox='0 0 1 1'></svg>", properties: {} } }), "<svg viewBox='0 0 1 1'></svg>");
  assert.equal(X.viewIcon({ icon: { svg: "<script>x</script>" } }), "");
  assert.equal(X.viewIcon({ icon: "x" }), "");
  assert.equal(X.viewIcon({}), "");
});

test("a view's own layout at a size, and following the larger one again", () => {
  const raw = {
    views: { v: { id: "v", layout: { LARGE: "l0" } } },
    layouts: { l0: { type: "FIXED", content: { 0: { type: "WIDGET", widgetId: "w1", bbox: {} } }, order: ["0"] } },
    widgets: { w1: { id: "w1", uri: "widgets/common/text/" } },
  };
  assert.equal(X.viewLayoutFollows(raw.views.v, "SMALL"), true);
  assert.equal(X.viewLayoutFollows(raw.views.v, "LARGE"), false);
  const id = X.ownViewLayout(raw, "v", "SMALL");
  assert.ok(id && id !== "l0" && raw.layouts[id]);
  assert.equal(raw.views.v.layout.SMALL, id);
  assert.equal(X.viewLayoutFollows(raw.views.v, "SMALL"), false);
  X.followViewLayout(raw, "v", "SMALL");
  assert.equal(raw.views.v.layout.SMALL, undefined);
  assert.equal(raw.layouts[id], undefined);
  assert.ok(raw.widgets.w1, "a widget the larger layout holds stays");
  assert.equal(X.ownViewLayout(raw, "gone", "SMALL"), null);
});
