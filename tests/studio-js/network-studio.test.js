// New item › Network analysis service (ADR-322 §5.3): which field each choice is guessed from, which fields a numeric
// choice may offer, and what a publish says — including the parts a publisher has to fix, unconnected streets and
// one-way values nobody recognised.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

// The console's own escape, as console.js defines it.
globalThis.h = value => String(value ?? "").replace(/[&<>"']/g,
  c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

const N = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "network-studio.js"));

const osm = [
  { name: "osm_id", numeric: true }, { name: "name", numeric: false }, { name: "oneway", numeric: false },
  { name: "maxspeed", numeric: true }, { name: "highway", numeric: false },
];

test("an OpenStreetMap layer's fields fill themselves", () => {
  assert.equal(N.netGuess(osm, true, [/^maxspeed$/i, /speed/i]), "maxspeed");
  assert.equal(N.netGuess(osm, false, [/^oneway$/i]), "oneway");
  assert.equal(N.netGuess(osm, false, [/^name$/i, /street/i]), "name");
});

test("a speed is never guessed from a text field", () => {
  const fields = [{ name: "speed_text", numeric: false }, { name: "kmh", numeric: true }];
  assert.equal(N.netGuess(fields, true, [/speed/i, /^kmh$/i]), "kmh");
  assert.equal(N.netGuess([{ name: "speed_text", numeric: false }], true, [/speed/i]), "");
});

test("a numeric choice offers only numbers, and keeps the one picked", () => {
  const html = N.netFieldOptions(osm, true, "maxspeed");
  assert.match(html, /^<option value="">None<\/option>/);
  assert.match(html, /<option value="maxspeed" selected>maxspeed<\/option>/);
  assert.doesNotMatch(html, /oneway/);
});

test("a field's alias is shown beside its name, escaped", () => {
  const html = N.netFieldOptions([{ name: "ad", alias: "Sokak <adı>", numeric: false }], false, "");
  assert.match(html, /Sokak &lt;adı&gt; \(ad\)/);
});

test("a clean publish says its counts, without a build time; the address is a link beside it", () => {
  const said = N.netReportSentence({
    name: "streets", title: "Streets", url: "https://gis.example/rest/services/Network/streets/NAServer",
    report: { edges: 12, junctions: 9, parts: 1, largestPart: 12, unknownOneWay: 0, skippedNoShape: 0, hasTime: true, milliseconds: 0 },
  });
  assert.equal(said, "Published Streets: 12 streets, 9 junctions.");
  assert.doesNotMatch(said, /ms|https:/);
});

test("a publish says what the publisher should fix", () => {
  const said = N.netReportSentence({
    url: "u",
    report: { edges: 100, junctions: 80, parts: 3, largestPart: 90, unknownOneWay: 4, skippedNoShape: 2, hasTime: false, milliseconds: 5 },
  });
  assert.match(said, /fall into 3 unconnected parts; the largest has 90 of the 100/);
  assert.match(said, /4 one-way values were not recognised and are driven both ways/);
  assert.match(said, /2 rows had no line/);
  assert.match(said, /answers by distance only/);
});

test("the routing choice offers the operator's Valhalla after the network services, and keeps the chosen one", () => {
  const html = N.netChoiceOptions(
    [{ name: "streets", title: "Streets", sharing: "organization" }, { name: "net_245ac7", title: "net_245ac7", sharing: "private" }],
    { name: "Utilities/Routing", title: "Valhalla routing (auto)", sharing: "organization" },
    "Utilities/Routing");
  assert.match(html, /^<option value="streets">Streets — streets · Organization<\/option>/);
  // A title that is its name is said once (design review 2026-12-08, item 9).
  assert.match(html, /<option value="net_245ac7">net_245ac7 · Owner only<\/option>/);
  assert.match(html, /<option value="Utilities\/Routing" selected>Valhalla routing \(auto\) — Utilities\/Routing · Organization<\/option>$/);
  assert.doesNotMatch(N.netChoiceOptions([], null, ""), /Valhalla/);
});

test("a published row says its sharing, and its name only when the title differs", () => {
  assert.equal(N.netRowFacts({ name: "net_245ac7", title: "net_245ac7", sharing: "private", layer: { title: "Roads" } }), "Owner only · Roads");
  assert.equal(N.netRowFacts({ name: "streets", title: "City streets", sharing: "organization" }), "streets · Organization");
});

const fields = [
  { name: "street", type: "Text", numeric: false }, { name: "kmh", type: "Double", numeric: true },
  { name: "mins", type: "Double", numeric: true },
];
const form = (mapping, name = "streets") => ({ name, mapping: { speedField: null, minutesField: null, defaultSpeedKmh: null, ...mapping } });

test("the form is checked in plain words, and the refusal names the control to fix", () => {
  assert.deepEqual(N.netCheck(form({ speedField: "street" }), fields),
    { field: "netSpeed", text: "The speed field must hold numbers; street holds text. Choose another." });
  assert.equal(N.netCheck(form({}, "bad name"), fields).field, "netName");
  assert.equal(N.netCheck(form({ speedField: "kmh", minutesField: "mins" }), fields).field, "netMinutes");
  assert.equal(N.netCheck(form({ defaultSpeedKmh: 0 }), fields).field, "netDefault");
  assert.equal(N.netCheck(form({ speedField: "kmh", defaultSpeedKmh: 50 }), fields), null);
});

test("a refusal from the server is said in Studio's words, on the control it is about", () => {
  assert.deepEqual(N.netRefusal("speedField names 'street', which is not a number.", fields),
    { field: "netSpeed", text: "The speed field must hold numbers; street holds text. Choose another." });
  assert.equal(N.netRefusal("A network service named 'x' already exists. Choose another name.", fields).field, "netName");
  assert.equal(N.netRefusal("oneWayField names 'dir', which the layer does not have. Its fields: a, b.", fields).field, "netOneway");
  assert.equal(N.netRefusal("The layer has no lines to build a network from.", fields).field, "netLayer");
  assert.deepEqual(N.netRefusal("Something else.", fields), { field: "netSays", text: "It was not published: Something else." });
});

test("a layer with no lines is said when it is picked, and cannot be published from", () => {
  assert.equal(N.netLinesSentence({ lines: 0 }, 4).usable, false);
  const some = N.netLinesSentence({ lines: 1200 }, 4);
  assert.equal(some.usable, true);
  assert.match(some.text, /^1,200 lines and 4 fields/);
  assert.match(N.netLinesSentence({ lines: 1000000, linesAtLeast: true }, 2).text, /^1,000,000 or more lines/);
});

test("the item page says the mapping and the network in words", () => {
  const facts = Object.fromEntries(N.netMappingFacts({ speedField: "kmh", speedUnits: "mph", oneWayField: null }));
  assert.equal(facts["Speed field"], "kmh (mph)");
  assert.equal(facts["One-way field"], "None: every street both ways");
  assert.match(N.netNetworkFact({}), /^Not built since the server started/);
  assert.match(N.netNetworkFact({ report: { edges: 12, junctions: 9, parts: 2 } }), /^12 streets, 9 junctions, in 2 unconnected parts/);
});

test("the routing card points a private choice at its item's Share", () => {
  assert.match(N.netShareLink({ id: "abc", title: "Streets", sharing: "private" }), /href="\/studio\/item\/abc">Share it from its item page/);
  assert.equal(N.netShareLink({ name: "Utilities/Routing" }), "");
});

test("a chosen service that is no longer listed is said to wait in the recycle bin, and stays the selection", () => {
  const answer = { services: [{ name: "streets", title: "Streets", sharing: "organization" }], chosen: "gone" };
  assert.match(N.netChoiceSentence(answer), /^gone was deleted and waits in the recycle bin/);
  assert.match(N.netChoiceOptions(answer.services, null, "gone"), /<option value="gone" selected>gone · in the recycle bin<\/option>$/);
  assert.equal(N.netChoiceSentence({ services: answer.services, chosen: "streets" }), "Clients use streets.");
  assert.equal(N.netChoiceSentence({ services: answer.services, chosen: null }), "Clients are offered no routing service.");
});

test("deleting the chosen routing service warns; deleting another does not", () => {
  assert.match(N.netChosenWarning("streets", "streets"), /portal's routing service/);
  assert.equal(N.netChosenWarning("other", "streets"), "");
  assert.equal(N.netChosenWarning("streets", null), "");
});

test("a scope is said in the Share dialog's words", () => {
  assert.equal(N.netScope("organization"), "Organization");
  assert.equal(N.netScope("private"), "Owner only");
  assert.match(N.netWhen(Date.UTC(2026, 11, 8, 15, 51)), /2026/);
});
