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

test("a clean publish says its counts and its address", () => {
  const said = N.netReportSentence({
    url: "https://gis.example/rest/services/Network/streets/NAServer",
    report: { edges: 12, junctions: 9, parts: 1, largestPart: 12, unknownOneWay: 0, skippedNoShape: 0, hasTime: true, milliseconds: 3 },
  });
  assert.equal(said, "Published: 12 streets, 9 junctions, built in 3 ms. Clients reach it at https://gis.example/rest/services/Network/streets/NAServer.");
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
    [{ name: "streets", title: "Streets", sharing: "organization" }],
    { name: "Utilities/Routing", title: "Valhalla routing (auto)", sharing: "organization" },
    "Utilities/Routing");
  assert.match(html, /^<option value="streets">Streets \(streets, organization\)<\/option>/);
  assert.match(html, /<option value="Utilities\/Routing" selected>Valhalla routing \(auto\) — Utilities\/Routing, organization<\/option>$/);
  assert.doesNotMatch(N.netChoiceOptions([], null, ""), /Valhalla/);
});
