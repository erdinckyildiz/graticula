// Organization › Settings › Geocoding (D-529, ADR-326 §5.7): the moves the Move up and Move down buttons make, and what
// the page says about the order, including Photon on a server that has none configured.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const O = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "locator-order.js"));

const photon = { id: "photon", title: "Photon geocoder (OpenStreetMap)", available: true };
const own = { id: "a1", title: "Ankara addresses", available: true };
const other = { id: "b2", title: "İzmir addresses", available: true };

test("an entry moves one place up or down, and not past either end", () => {
  const list = [photon, own, other];
  assert.deepEqual(O.loMove(list, 1, -1).map(e => e.id), ["a1", "photon", "b2"]);
  assert.deepEqual(O.loMove(list, 1, 1).map(e => e.id), ["photon", "b2", "a1"]);
  assert.deepEqual(O.loMove(list, 0, -1).map(e => e.id), ["photon", "a1", "b2"]);
  assert.deepEqual(O.loMove(list, 2, 1).map(e => e.id), ["photon", "a1", "b2"]);
  // The list it was given is not changed: the saved order is compared with the one on screen.
  assert.deepEqual(list.map(e => e.id), ["photon", "a1", "b2"]);
});

test("two orders are the same only with the same entries in the same order", () => {
  assert.ok(O.loSame([photon, own], [photon, own]));
  assert.ok(!O.loSame([photon, own], [own, photon]));
  assert.ok(!O.loSame([photon, own], [photon]));
});

test("the page says which locator clients try first, then the rest", () => {
  assert.equal(O.loOrderSentence([own, photon]),
    "Clients try Ankara addresses first, then Photon geocoder (OpenStreetMap). Each is offered only to people who may use it.");
  assert.equal(O.loOrderSentence([]), "Clients are offered no locator: Map Viewer's search and the Search widget find no addresses.");
});

test("Photon in the order on a server with none configured is said, and not counted as offered", () => {
  const missing = { ...photon, available: false };
  assert.equal(O.loLabel(missing), "Photon geocoder (OpenStreetMap)", "its tag says Not available on this server");
  assert.equal(O.loOrderSentence([missing, own]),
    "Clients try Ankara addresses first. Each is offered only to people who may use it.");
  assert.equal(O.loLabel(photon), "Photon geocoder (OpenStreetMap) — OpenStreetMap search");
  assert.equal(O.loLabel(own), "Ankara addresses — Your locator");
});

test("a move is said with the place it went to", () => {
  assert.equal(O.loMovedSentence(own, 0, 3), "Ankara addresses moved to 1 of 3.");
});

test("G1: a changed order says the saved one and the one Save would write", () => {
  assert.equal(O.loDirtySentence([own, other], [other, own]),
    "Saved order: Ankara addresses, then İzmir addresses. Saving changes it to: İzmir addresses, then Ankara addresses.");
  assert.equal(O.loDirtySentence([], [own]), "Saved order: none. Saving changes it to: Ankara addresses.");
});
