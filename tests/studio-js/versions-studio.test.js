"use strict";
// ADR-369 §5.10: what the Versions dialog decides before it asks the server anything.
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const V = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "versions-studio.js"));

const fields = [{ name: "objectid", type: "esriFieldTypeOID", editable: false }, { name: "name", type: "esriFieldTypeString", editable: true },
  { name: "code", type: "esriFieldTypeInteger", editable: true }, { name: "edited", type: "esriFieldTypeDate", editable: false }];
const f = (id, name, code, x) => ({ attributes: { objectid: id, name, code, edited: id }, geometry: x === undefined ? undefined : { x, y: 0 } });

test("an owner's name may hold full stops, a version's may not", () => {
  assert.deepEqual(V.bvsParts("ann.b@example.org.Bridge"), { owner: "ann.b@example.org", name: "Bridge" });
});

test("the reader's own session elsewhere is told from this page's and from other people's", () => {
  const locks = [{ versionGuid: "{AA}", lockOwner: "Ann", sessionId: "{S2}" }, { versionGuid: "{AA}", lockOwner: "bob", sessionId: null }, { versionGuid: "{BB}", lockOwner: "ann" }];
  const held = V.bvsLocks(locks, "aa", "ann", "s1");
  assert.equal(held.own, null);
  assert.equal(held.mineElsewhere.sessionId, "{S2}");
  assert.deepEqual(held.others.map(l => l.lockOwner), ["bob"]);
  assert.equal(V.bvsLocks(locks, "aa", "ann", "s2").mineElsewhere, null);
});

const answer = { conflicts: [{ layerId: 3,
  updateUpdateConflicts: [{ branchVersion: f(1, "b", 1, 5), ancestorVersion: f(1, "a", 1, 5), defaultVersion: f(1, "d", 1, 6), isInspected: false }],
  updateDeleteConflicts: [{ branchVersion: f(2, "b", 1), ancestorVersion: f(2, "a", 1) }],
  deleteUpdateConflicts: [{ ancestorVersion: f(4, "a", 1), defaultVersion: f(4, "a", 9), isInspected: true }] }] };

test("the server's three lists are read as one, and a conflict shows only what differs", () => {
  const all = V.bvsConflicts(answer, () => "OBJECTID");
  assert.deepEqual(all.map(c => [c.layer, c.kind, c.id, c.done]), [[3, "both", 1, false], [3, "deletedThere", 2, false], [3, "deletedHere", 4, true]]);
  assert.deepEqual(all.map(c => V.bvsRows(c, fields).map(r => r.field.name)), [["name"], ["name"], ["code"]]);
  assert.deepEqual(all.map(V.bvsShapeDiffers), [true, false, false]);
});

test("the default's side is an edit, a deletion or a row brought back, and writes no field the server stamps", () => {
  const took = V.bvsTakeDefault(V.bvsConflicts(answer, () => "objectid"), fields, "objectid");
  assert.deepEqual(took.updates, [{ attributes: { name: "d", code: 1, objectid: 1 }, geometry: { x: 6, y: 0 } }]);
  assert.deepEqual([took.deletes, took.restores], [[2], [4]]);
});

test("the box around two shapes holds both, and a single point still has a size", () => {
  const box = V.bvsBox([{ x: 0, y: 0 }, { rings: [[[0, 0], [10, 0], [10, 5]]] }]);
  assert.ok(box.x < 0 && box.x + box.size > 10);
  assert.ok(V.bvsBox([{ x: 3, y: 3 }]).size > 0);
  assert.equal(V.bvsBox([null, undefined]), null);
});
