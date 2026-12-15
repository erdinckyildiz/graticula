// What an author's dashboard looks like: its resource theme, its indicators' settings and icons, its widgets' colours,
// and the rich text styles kept (ADR-355, 2026-12-15). Shapes written by hand after the corpus counts; no corpus value.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const D = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "dashboard-core.js"));

const dash = theme => ({ version: 27, theme, widgets: [], layout: {} });

test("a resource theme is named by read(), a defined one is not", () => {
  assert.equal(D.read(dash({ type: "resource", id: "user" })).themeResource, "user");
  assert.equal(D.read(dash({ type: "defined", id: "dark" })).themeResource, null);
  assert.equal(D.read(dash({ type: "defined", id: "dark" })).theme, "dark");
  assert.equal(D.read(dash("light")).themeResource, null);
  // an id that could walk out of themes/ is refused
  assert.equal(D.read(dash({ type: "resource", id: "../x" })).themeResource, null);
});

test("themeFromResource maps the colour scheme, corners and spacing, and refuses what is not a colour", () => {
  const t = D.themeFromResource({
    colorScheme: { mode: "light", backgroundColor: "#b22a2d", foregroundColor1: "#ffffff", textColor1: "#151515", textColor2: "#4a4a4a",
      brandColor: "#007ac2", textLinkColor: "#00619b", borderColor2: "#d4d4d4", statusDangerColor: "#D83020" },
    corners: "square", spacing: "compact",
  });
  assert.equal(t.mode, "light");
  assert.equal(t.corners, "square");
  assert.equal(t.spacing, "compact");
  assert.equal(t.vars["--db-page"], "#b22a2d");
  assert.equal(t.vars["--db-element"], "#ffffff");
  assert.equal(t.vars["--db-text"], "#151515");
  assert.equal(t.vars["--db-link"], "#00619b");
  assert.ok(t.vars["--db-danger"], "a danger colour that reads on white is kept");
  const bad = D.themeFromResource({ colorScheme: { backgroundColor: "red;background:url(x)", textColor1: "expression(1)" }, corners: "wobbly", spacing: 7 });
  assert.equal(bad.vars["--db-page"], undefined);
  assert.equal(bad.vars["--db-text"], undefined);
  assert.equal(bad.corners, null);
  assert.equal(bad.spacing, null);
  assert.deepEqual(D.themeFromResource(null).vars, {});
});

test("on a dark ground, theme text that would not read is replaced by the theme's ink", () => {
  const t = D.themeFromResource({ colorScheme: { mode: "dark", foregroundColor1: "#1f1f1f", textColor1: "#ffffff", textColor2: "#2a2a2a",
    brandColor: "#0a1a40", statusDangerColor: "#3a0000" } });
  assert.equal(t.vars["--db-muted"], "#ffffff");
  assert.equal(t.vars["--db-tab-text"], "#ffffff");
  assert.equal(t.vars["--db-tab-active"], "#ffffff");
  assert.equal(t.vars["--db-danger"], "#ffffff");
});

test("an indicator below its reference draws with belowReferenceSettings", () => {
  const w = { defaultSettings: { backgroundColor: "#a30a0a" }, belowReferenceSettings: { backgroundColor: "#8f8f8f" } };
  assert.equal(D.indicatorSettings(w, 0, 1).backgroundColor, "#8f8f8f");
  assert.equal(D.indicatorSettings(w, 3, 1).backgroundColor, "#a30a0a", "above, with no aboveReferenceSettings: the default");
  assert.equal(D.indicatorSettings(w, 0, null).backgroundColor, "#a30a0a", "no reference: the default");
  assert.equal(D.indicatorSettings({ defaultSettings: {}, aboveReferenceSettings: { backgroundColor: "#00ff00" } }, 5, 1).backgroundColor, "#00ff00");
  assert.deepEqual(D.indicatorSettings({}, 1, 2), {});
});

test("indicatorSpec carries the settings' background, ink and icon", () => {
  const icon = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10"><path d="M0 0h10v10z"/></svg>';
  const widget = { raw: {
    defaultSettings: { backgroundColor: "#2e2e2e", textColor: "#ffffff", middleSection: { fontSize: 80, textInfo: { text: "{value}" }, iconInfo: { icon, align: "right", fillColor: "#ffffff" } },
      topSection: { fontSize: 40, textInfo: { text: "Tornado" } } },
    belowReferenceSettings: { backgroundColor: "#8f8f8f", middleSection: { textInfo: { text: "{value}" }, iconInfo: { icon, align: "left" } } },
  } };
  const above = D.indicatorSpec(widget, { main: 2, reference: 1 }, null, "en");
  assert.equal(above.background, "#2e2e2e");
  assert.equal(above.top.colour, "#ffffff", "the settings' ink colours a line that names none");
  assert.equal(above.top.size, 40);
  assert.equal(above.icon.align, "right");
  assert.equal(above.icon.colour, "#ffffff");
  const below = D.indicatorSpec(widget, { main: 0, reference: 1 }, null, "en");
  assert.equal(below.background, "#8f8f8f");
  assert.equal(below.icon.align, "left");
  assert.equal(below.icon.colour, null);
});

test("indicatorIcon takes only an SVG, and not a huge one", () => {
  assert.equal(D.indicatorIcon({ iconInfo: { icon: "<img src=x onerror=alert(1)>" } }), null);
  assert.equal(D.indicatorIcon({ iconInfo: { icon: "<svg>" + "x".repeat(100001) + "</svg>" } }), null);
  assert.equal(D.indicatorIcon({}), null);
  assert.equal(D.indicatorIcon({ iconInfo: { icon: '<svg xmlns="http://www.w3.org/2000/svg"/>', align: "top" } }).align, "left");
});

test("widgetColours reads a widget's own colours and its caption band", () => {
  const c = D.widgetColours({ backgroundColor: "#0294b5", textColor: "#ffffff", headerBackgroundColor: "#222", headerTextColor: "rgb(255, 255, 255)" });
  assert.deepEqual(c, { background: "#0294b5", text: "#ffffff", headerBackground: "#222", headerText: "rgb(255, 255, 255)" });
  assert.deepEqual(D.widgetColours({ backgroundColor: "url(x)" }), { background: null, text: null, headerBackground: null, headerText: null });
});

test("rich text keeps the sizes and type its authors set, and still nothing that places or loads", () => {
  const out = D.sanitizeHtml('<img src="a.png" style="width: 70px; height: 70px; float: left; position: fixed; z-index: 99"><span style="font-family: Avenir; letter-spacing: 1px; background-image: url(x)">t</span>');
  assert.match(out, /width: 70px/);
  assert.match(out, /float: left/);
  assert.match(out, /font-family: Avenir/);
  assert.match(out, /letter-spacing: 1px/);
  assert.doesNotMatch(out, /position/);
  assert.doesNotMatch(out, /z-index/);
  assert.doesNotMatch(out, /url\(/);
});

test("an unreadable author colour keeps its hue, moved only as far as it must to read (UX review, finding 3)", () => {
  const moved = D.nearestReadable("#e69138", "#ffffff", 4.5);
  assert.notEqual(moved, "#151515");
  assert.ok(D.contrast(moved, "#ffffff") >= 4.5);
  const [r, g, b] = D.rgbOf(moved);
  assert.ok(r > g && g > b, `still orange: ${moved}`);
  assert.equal(D.nearestReadable("#0b5394", "#ffffff", 4.5), "#0b5394");
  assert.equal(D.nearestReadable("var(--x)", "#ffffff", 4.5), null);
});

test("a filled card has one ink, the one that reads better on its fill (UX review, finding 1)", () => {
  assert.equal(D.cardInk("#0b5394"), "#ffffff");
  assert.equal(D.cardInk("#777777"), "#000000");
  assert.equal(D.cardInk("#ffd966"), "#151515");
  assert.ok(D.contrast(D.cardInk("#777777"), "#777777") >= 4.5);
});
