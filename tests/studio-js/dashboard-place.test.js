// Placing, moving and copying widgets on the designer's canvas (ADR-354, 2026-12-15). Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const D = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "dashboard-core.js"));

let n = 0;
const seq = () => ((n++ % 97) + 1) / 100;
const item = id => ({ type: "itemLayoutElement", id, width: 1, height: 1 });
const w = (id, extra = {}) => ({ id, type: "indicatorWidget", name: id, ...extra });

/** a | b, side by side, and c filtering both. */
function dash() {
  return {
    desktopView: {
      widgets: [w("a"), w("b"), w("c", { events: [{ type: "selectionChanged", actions: [{ type: "filter", targetId: "a" }, { type: "filter", targetId: "b" }] }] })],
      layout: { type: "dockingLayout", rootElement: { type: "stackLayoutElement", id: "root", orientation: "col", width: 1, height: 1,
        elements: [{ ...item("a"), width: 0.5 }, { ...item("b"), width: 0.5 }, { ...item("c") }] } },
      header: { type: "header", title: "t", selectors: [w("s", { type: "categorySelectorWidget" })] },
    },
  };
}
const root = raw => raw.desktopView.layout.rootElement;
const ids = node => (node.elements || []).map(e => e.type === "itemLayoutElement" ? e.id : `${e.type.replace("LayoutElement", "")}(${ids(e).join(",")})`);

test("a widget moved beside another keeps every action that targets it", () => {
  const raw = dash();
  assert.equal(D.placeWidget(raw, "a", "c", "below", seq), true);
  assert.deepEqual(ids(root(raw)), ["b", "stack(c,a)"]);
  assert.deepEqual(raw.desktopView.widgets.find(x => x.id === "c").events[0].actions.map(a => a.targetId), ["a", "b"]);
  assert.equal(raw.desktopView.widgets.length, 3);
});

test("left and above put the widget before its neighbour; right and below after", () => {
  let raw = dash();
  D.placeWidget(raw, "c", "a", "left", seq);
  assert.deepEqual(ids(root(raw)), ["c", "a", "b"]);
  raw = dash();
  D.placeWidget(raw, "c", "b", "above", seq);
  assert.deepEqual(ids(root(raw)), ["a", "stack(c,b)"]);
});

test("a move onto itself, an unknown widget or a header selector changes nothing", () => {
  const raw = dash();
  const before = JSON.stringify(raw);
  assert.equal(D.placeWidget(raw, "a", "a", "right"), false);
  assert.equal(D.placeWidget(raw, "a", "zz", "right"), false);
  assert.equal(D.placeWidget(raw, "s", "a", "right"), false);
  assert.equal(D.placeWidget(raw, "a", "b", "middle"), false);
  assert.equal(JSON.stringify(raw), before);
});

test("moving a widget out of two tabs leaves the other one alone, without a tab set of one", () => {
  const raw = dash();
  root(raw).elements = [{ type: "tabsLayoutElement", id: "t", width: 0.6, height: 1, elements: [{ ...item("a"), tabName: "A" }, { ...item("b"), tabName: "B" }] }, { ...item("c"), width: 0.4 }];
  assert.equal(D.placeWidget(raw, "a", "c", "right", seq), true);
  assert.deepEqual(ids(root(raw)), ["b", "c", "a"]);
  assert.equal(root(raw).elements[0].tabName, undefined);
});

test("a copy has its own id and name and sits beside the original; a header selector is copied in the header", () => {
  const raw = dash();
  const copy = D.duplicateWidget(raw, "a", seq);
  assert.notEqual(copy.id, "a");
  assert.equal(copy.name, "a (copy)");
  assert.deepEqual(ids(root(raw)).slice(0, 2), ["a", copy.id]);
  const sel = D.duplicateWidget(raw, "s", seq);
  assert.deepEqual(raw.desktopView.header.selectors.map(x => x.id), ["s", sel.id]);
  assert.equal(D.duplicateWidget(raw, "nope"), null);
});

test("adding beside a widget still works after the layout code was shared with moving", () => {
  const raw = dash();
  D.addWidget(raw, w("d"), "b", "below", seq);
  assert.deepEqual(ids(root(raw)), ["a", "stack(b,d)", "c"]);
  D.addWidget(raw, w("e"), null, "end", seq);
  assert.equal(ids(root(raw)).at(-1), "e");
});
