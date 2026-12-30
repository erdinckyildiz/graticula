// A web map pop-up made of elements (D-569): popupInfo.popupElements — text, fields, media, attachments, relationship,
// expression — developers.arcgis.com/web-map-specification/objects/popupElement/ and
// developers.arcgis.com/arcade/profiles/popup-element/.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const W = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const A = require(path.join(W, "arcade.js"));
const PA = require(path.join(W, "popup-arcade.js"));
const PE = require(path.join(W, "popup-elements.js"));

const attributes = { objectid: 3, name: "Ada <b>&</b>", pop: 30, households: 10, photo: "https://example.org/a.jpg", site: "javascript:alert(1)" };
const fields = [
  { name: "objectid", type: "esriFieldTypeOID" }, { name: "name", type: "esriFieldTypeString", alias: "Name" },
  { name: "pop", type: "esriFieldTypeInteger", alias: "Population" }, { name: "households", type: "esriFieldTypeInteger" },
  { name: "photo", type: "esriFieldTypeString" }, { name: "site", type: "esriFieldTypeString" },
];

/** A context as the map viewer gives one, over plain attributes and the evaluated expressions. */
function context(overrides = {}, evaluated = null) {
  const raw = name => {
    if (evaluated && PA.expressionName(name) !== null) return PA.display(evaluated.values.get(PA.expressionName(name)));
    return attributes[name] ?? null;
  };
  return {
    key: "L:3",
    attributes,
    value: name => { const v = raw(name); return v === null || v === undefined ? "—" : String(v); },
    raw,
    number: name => Number(raw(name)),
    label: name => (fields.find(f => f.name === name) || {}).alias || name,
    formatNumber: n => String(n),
    isSystem: name => name === "objectid",
    element: index => {
      if (!evaluated) return null;
      const name = PA.elementKey(index);
      if (evaluated.errors.has(name)) return { error: evaluated.errors.get(name).message };
      try { return { value: PA.elementValue(evaluated.values.get(name)) }; } catch (e) { return { error: e.message }; }
    },
    attachments: () => ({ infos: [
      { id: 1, name: "front.jpg", contentType: "image/jpeg", size: 2048, keywords: "front" },
      { id: 2, name: "plan.pdf", contentType: "application/pdf", size: 10, keywords: "plan" },
      { id: 3, name: "back.jpg", contentType: "image/jpeg", size: 4096, keywords: "back,front" },
    ] }),
    related: () => ({ records: [{ attributes: { insp: "May" } }, { attributes: { insp: "June" } }, { attributes: { insp: "July" } }, { attributes: { insp: "Aug" } }],
      displayField: "insp", table: "Inspections" }),
    ...overrides,
  };
}

test("a pop-up is drawn from its elements only when it has one", () => {
  assert.equal(PE.usesElements({ description: "x" }), false);
  assert.equal(PE.usesElements({ popupElements: [] }), false);
  assert.equal(PE.usesElements({ popupElements: [{ type: "text", text: "a" }] }), true);
});

test("a text element's HTML is a safe subset with its fields filled in and escaped", () => {
  const html = PE.render({ popupElements: [{ type: "text",
    text: "<p style=\"color:red\" onclick=\"x()\">Name: <b>{name}</b></p><script>alert(1)</script><a href=\"{site}\">x</a><a href=\"https://e.org/?a=1&b=2\">ok</a><img src=\"{photo}\" onerror=\"x()\"><div>unclosed" }] }, context());
  assert.match(html, /<p>Name: <b>Ada &lt;b&gt;&amp;&lt;\/b&gt;<\/b><\/p>/);
  assert.doesNotMatch(html, /script|alert|onclick|onerror|style=|javascript/i);
  assert.match(html, /<a>x<\/a>/);
  assert.match(html, /<a href="https:\/\/e.org\/\?a=1&amp;b=2" target="_blank" rel="noopener noreferrer">ok<\/a>/);
  assert.match(html, /<img src="https:\/\/example.org\/a.jpg" alt="" loading="lazy" referrerpolicy="no-referrer" class="pimage">/);
  // Every element opened is closed inside the element's own section.
  assert.match(html, /<div>unclosed<\/div><\/div><\/section>$/);
});

test("sanitize drops a stray closing tag and an entity-hidden scheme", () => {
  assert.equal(PE.sanitize("a</div></section>b"), "ab");
  assert.equal(PE.sanitize("<a href=\"java&#115;cript:x\">y</a>"), "<a>y</a>");
  assert.equal(PE.sanitize("<a href=\" javascript:x\">y</a>"), "<a>y</a>");
  assert.equal(PE.sanitize("1 < 2 & 3 &amp; <b>4</b>"), "1 &lt; 2 &amp; 3 &amp; <b>4</b>");
  assert.equal(PE.sanitize("<style>p{}</style><b>k</b>"), "<b>k</b>");
});

test("a fields element shows its own field infos, else the pop-up's, else every attribute but the system ones", () => {
  const own = PE.render({ fieldInfos: [{ fieldName: "pop", visible: true }],
    popupElements: [{ type: "fields", title: "About {name}", fieldInfos: [{ fieldName: "name", label: "Who", visible: true }, { fieldName: "pop", visible: false }] }] }, context());
  assert.match(own, /<h5 class="pe-title">About Ada &lt;b&gt;&amp;&lt;\/b&gt;<\/h5>/);
  assert.match(own, /<th scope="row" translate="no">Who<\/th>/);
  assert.doesNotMatch(own, /Population/);
  const shared = PE.render({ fieldInfos: [{ fieldName: "pop", visible: true }], popupElements: [{ type: "fields" }] }, context());
  assert.match(shared, /<th scope="row" translate="no">Population<\/th><td>30<\/td>/);
  const every = PE.render({ popupElements: [{ type: "fields" }] }, context());
  assert.match(every, /Population/);
  assert.doesNotMatch(every, />objectid</);
});

test("a media element draws an image from a web address only, and a chart in SVG with its values as a hidden table", () => {
  const html = PE.render({ popupElements: [{ type: "media", mediaInfos: [
    { type: "image", title: "Photo of {name}", value: { sourceURL: "{photo}", linkURL: "{site}" } },
    { type: "image", value: { sourceURL: "{site}" } },
    { type: "piechart", title: "Shares", value: { fields: ["pop", "households"] } },
    { type: "columnchart", value: { fields: ["pop"], normalizeField: "households" } },
  ] }] }, context());
  assert.match(html, /<img class="pimage" src="https:\/\/example.org\/a.jpg" alt="Photo of Ada/);
  assert.doesNotMatch(html, /javascript/);
  assert.match(html, /Population<\/th><td>.*30 \(75%\)/s);
  assert.match(html, /households<\/th><td>.*10 \(25%\)/s);
  assert.match(html, /<table class="pe-chart pe-sr"><caption>Column chart<\/caption>/);
  assert.match(html, /Population<\/th><td>3<\/td>/);
  // Drawn: a pie of two slices (75% is the large arc) with a legend, and one column.
  assert.equal((html.match(/<path d="M 60 60/g) || []).length, 2);
  assert.match(html, /A 54 54 0 1 1/);
  assert.match(html, /<ul class="pe-legend" aria-hidden="true">/);
  assert.equal((html.match(/<rect /g) || []).length, 1);
  assert.doesNotMatch(html, /each value's share/);
});

test("bar and line charts are drawn, and a chart of one value is a whole pie", () => {
  const html = PE.render({ popupElements: [{ type: "media", mediaInfos: [
    { type: "barchart", value: { fields: ["pop", "households"] } },
    { type: "linechart", value: { fields: ["pop", "households"] } },
    { type: "piechart", value: { fields: ["pop"] } },
  ] }] }, context());
  assert.equal((html.match(/<rect /g) || []).length, 2);
  assert.match(html, /<polyline points="/);
  assert.match(html, /<circle cx="60" cy="60" r="54"/);
});

test("the expressions an element names are found in its strings and its fields' rows, not in an Arcade element's script", () => {
  const uses = PE.expressionUses({ popupElements: [
    { type: "text", text: "rated {expression/Expr0} and {name}" },
    { type: "fields", fieldInfos: [{ fieldName: "expression/e1" }, { fieldName: "name" }] },
    { type: "media", title: "{ expression/e2 }", mediaInfos: [] },
    { type: "expression", expressionInfo: { expression: "return '{expression/zz}'" } },
  ] });
  assert.deepEqual(uses, [{ name: "expr0", element: "Text", index: 0, kind: "Text" }, { name: "e1", element: "Fields", index: 1, kind: "Fields" },
    { name: "e2", element: "Media: { expression/e2 }", index: 2, kind: "Media" }]);
});

test("an attachments element filters by exact keyword and by type, and lists images as thumbnails unless it is a list", () => {
  const html = PE.render({ popupElements: [{ type: "attachments", attachmentKeywords: ["front"], attachmentTypes: ["image"], displayType: "preview" }] }, context());
  assert.match(html, /front.jpg/);
  assert.match(html, /back.jpg/);
  assert.doesNotMatch(html, /plan.pdf/);
  assert.match(html, /data-pe-thumb="1"/);
  const list = PE.render({ popupElements: [{ type: "attachments", displayType: "list", orderByFields: [{ field: "ATT_NAME", order: "desc" }] }] }, context());
  assert.doesNotMatch(list, /pe-thumb/);
  assert.ok(list.indexOf("plan.pdf") < list.indexOf("front.jpg") && list.indexOf("front.jpg") < list.indexOf("back.jpg"));
  const waiting = PE.render({ popupElements: [{ type: "attachments" }] }, context({ attachments: () => ({ pending: true }) }));
  assert.match(waiting, /Reading the attachments/);
});

test("a relationship element shows displayCount records by the related table's display field", () => {
  const html = PE.render({ popupElements: [{ type: "relationship", relationshipId: 0, displayCount: 2, title: "Inspections" }] }, context());
  assert.match(html, /4 records, the first 2 shown/);
  assert.match(html, /<li>May<\/li><li>June<\/li><\/ul>/);
  assert.deepEqual(PE.needs({ popupElements: [{ type: "relationship", relationshipId: 0 }, { type: "attachments" }] }), { attachments: true, relationships: [0] });
});

test("an expression element is evaluated with the pop-up profile and drawn as the element it answers", () => {
  const popup = { popupElements: [
    { type: "text", text: "Density {expression/d}" },
    { type: "expression", expressionInfo: { title: "Table", returnType: "dictionary",
      expression: "return { type: 'fields', fieldInfos: [{ fieldName: 'per' , label: 'Per household' }], attributes: { per: $feature.pop / $feature.households } }" } },
    { type: "expression", expressionInfo: { expression: "return { type: 'text', text: '<b>' + $feature.name + '</b>' }" } },
    { type: "expression", expressionInfo: { title: "Wrong", expression: "return 'plain text'" } },
  ], expressionInfos: [{ name: "d", expression: "$feature.pop / 2", returnType: "number" }] };
  const compiled = PA.compile(popup);
  assert.deepEqual([...compiled.referenced].sort(), ["#element/1", "#element/2", "#element/3", "d"]);
  const evaluated = PA.evaluate(compiled, { attributes, fields, layer: { objectIdField: "objectid" }, zone: "UTC" });
  const html = PE.render(popup, context({}, evaluated));
  assert.match(html, /Density 15/);
  assert.match(html, /<th scope="row" translate="no">Per household<\/th><td>3<\/td>/);
  // The text an expression answers is HTML and goes through the same safe subset.
  assert.match(html, /<b>Ada <b><\/b><\/b>|<b>Ada <b>&amp;<\/b><\/b>/);
  // A plain value is not an element: an error, so the page names it under the pop-up.
  assert.throws(() => PA.elementValue(evaluated.values.get("#element/3")), /answers a dictionary/);
  assert.doesNotMatch(html, /plain text/);
});

test("without elements the pop-up's references are as before, and an image's address may name an expression", () => {
  const info = { description: "{expression/a}", fieldInfos: [{ fieldName: "expression/b", visible: true }],
    mediaInfos: [{ type: "image", value: { sourceURL: "{expression/c}" } }],
    expressionInfos: [{ name: "a", expression: "1" }, { name: "b", expression: "2" }, { name: "c", expression: "'https://x'" }] };
  assert.deepEqual([...PA.compile(info).referenced].sort(), ["a", "c"]);
});

test("an element is described by its kind and title for the Pop-up panel", () => {
  assert.equal(PE.describe({ type: "fields", title: "About" }), "Fields: About");
  assert.equal(PE.describe({ type: "expression", expressionInfo: { title: "Chart" } }), "Arcade element: Chart");
  assert.equal(PE.describe({ type: "utilityNetworkAssociations" }), "Utility network associations");
  assert.ok(A.toJson);
});
