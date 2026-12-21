// One feature's pop-up as a web map describes it (popup-card.js): the drawing the map viewer, dashboards and
// experiences share since ADR-361 §5.35 step 6. Pop-ups written by hand from the web map specification's popupInfo.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const PC = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "popup-card.js"));
const PE = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "popup-elements.js"));

const INFO = {
  objectIdField: "oid",
  fields: [
    { name: "oid", type: "esriFieldTypeOID" },
    { name: "name", type: "esriFieldTypeString", alias: "Tree name" },
    { name: "height", type: "esriFieldTypeDouble", alias: "Height" },
    { name: "kind", type: "esriFieldTypeSmallInteger", domain: { type: "codedValue", codedValues: [{ code: 1, name: "Broadleaf" }] } },
  ],
};
const ROW = { oid: 7, name: "oak <b>", height: 1234.567, kind: 1 };

test("a layer with no pop-up of its own lists every field but the system ones, by alias, coded values by name", () => {
  const html = PC.markup(null, { attributes: ROW, info: INFO });
  assert.match(html, /Tree name<\/th>\s*<td>oak &lt;b&gt;<\/td>/);
  assert.match(html, /Broadleaf/);
  assert.doesNotMatch(html, />oid</);
});

test("the web map's pop-up: its title, the fields it shows in order under their labels, each in its format", () => {
  const popup = { title: "Tree {name}", fieldInfos: [
    { fieldName: "height", label: "Height (m)", visible: true, format: { places: 1, digitSeparator: true } },
    { fieldName: "name", label: "Name", visible: true },
    { fieldName: "kind", label: "Kind", visible: false },
  ] };
  const html = PC.markup(popup, { attributes: ROW, info: INFO });
  assert.match(html, /^<h4 class="ptitle">Tree oak &lt;b&gt;<\/h4>/);
  assert.ok(html.indexOf("Height (m)") < html.indexOf(">Name<"));
  assert.match(html, /1,234\.6/);
  assert.doesNotMatch(html, /Kind/);
  assert.equal(PC.titleText(popup, { attributes: ROW, info: INFO }), "Tree oak <b>");
});

test("a description is drawn as text with its fields filled in, whatever markup it holds", () => {
  const html = PC.markup({ title: "", description: "<script>x</script>{name} is {height}", fieldInfos: [] }, { attributes: ROW, info: INFO });
  assert.match(html, /<p class="ptext">&lt;script&gt;x&lt;\/script&gt;oak &lt;b&gt; is 1234\.567<\/p>/);
});

test("an expression's answer stands where the pop-up names it, and a failed one is a dash", () => {
  const expressions = {
    get: name => (name === "expression/twice" ? { value: 4.5 } : name === "expression/bad" ? { error: "no" } : undefined),
    title: () => null, notes: () => "<div class=\"pnote\">n</div>",
  };
  const html = PC.markup({ fieldInfos: [{ fieldName: "expression/twice", label: "Twice" }, { fieldName: "expression/bad", label: "Bad" }] },
    { attributes: ROW, info: INFO, expressions });
  assert.match(html, /Twice<\/th><td>4\.5<\/td>/);
  assert.match(html, /Bad<\/th><td>—<\/td>/);
  assert.match(html, /class="pnote"/);
});

test("a pop-up made of elements is drawn by what the page lends, under the pop-up's title", () => {
  const popup = { title: "{name}", popupElements: [{ type: "text", text: "<b>{name}</b>" }] };
  const html = PC.markup(popup, { attributes: ROW, info: INFO, elements: ({ value }) => PE.render(popup, { value, attributes: ROW }) });
  assert.match(html, /^<h4 class="ptitle">oak &lt;b&gt;<\/h4><section class="pe pe-text"/);
});

test("the shared formats are the map viewer's: dates in the pop-up's format, numbers only when it gives one", () => {
  const at = new Date(2026, 11, 21, 18, 5).getTime();
  assert.equal(PC.formatValue(at, { dateFormat: "shortDate" }, "esriFieldTypeDate"), "12/21/2026");
  assert.equal(PC.formatValue(at, null, "esriFieldTypeDate"), "12/21/2026 6:05 PM");
  assert.equal(PC.formatValue(1234.5, null, "esriFieldTypeDouble"), "1234.5");
  assert.equal(PC.systemField("Shape__Area", null), true);
});
