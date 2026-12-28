// The Parcels dialog's pure half — ADR-371 §5.8.
const test = require("node:test");
const assert = require("node:assert/strict");
const P = require("../../src/Graticula.Host/wwwroot/parcels-studio.js");

const there = { name: "F", types: [{ name: "Lot", polygonLayerId: 12, lineLayerId: 9, administrative: false, strata: false }, { name: "Floor", polygonLayerId: 14, lineLayerId: 11, strata: true }] };

test("a set-up starts with the one polygon layer there is, and with a type to name otherwise", () => {
  assert.deepEqual(P.pclDraft(null, "Town", [{ id: 3, name: "Deeds" }]).types[0], { name: "Deeds", administrative: false, strata: false, polygonLayerId: 3, lineLayerId: null });
  const two = P.pclDraft(null, "Town", [{ id: 3, name: "A" }, { id: 4, name: "B" }]);
  assert.equal(two.name, "Town");
  assert.equal(two.types[0].name, "");
  assert.equal(two.types[0].polygonLayerId, null);
});

test("types that are there keep their layers when the set-up is sent", () => {
  const d = P.pclDraft(there, "Town", []);
  d.types.push({ name: " Road ", administrative: false, strata: false, polygonLayerId: null, lineLayerId: null });
  assert.deepEqual(P.pclSend(d, false), { name: "F", types: [
    { name: "Lot", administrative: false, strata: false, polygonLayerId: 12, lineLayerId: 9 },
    { name: "Floor", administrative: false, strata: true, polygonLayerId: 14, lineLayerId: 11 },
    { name: "Road", administrative: false, strata: false, polygonLayerId: null, lineLayerId: null }] });
  d.types.splice(0, 1);
  assert.deepEqual(P.pclGone(there, d), ["Lot"]);
  assert.deepEqual(P.pclGone(null, d), []);
});

test("what is wrong is named with the control it is about", () => {
  const d = P.pclDraft(null, "Town", []);
  assert.equal(P.pclWrong(d, false).at, "pcl-type-0-name");
  d.types[0].name = "Lot";
  assert.equal(P.pclWrong(d, false), null);
  assert.equal(P.pclWrong(d, true).at, "pcl-wkid");
  d.wkid = " 5254 ";
  assert.equal(P.pclWrong(d, true), null);
  assert.equal(P.pclSend(d, true).wkid, 5254);
  d.types.push({ ...d.types[0], name: "LOT" });
  assert.equal(P.pclWrong(d, true).at, "pcl-type-1-name");
  d.types[1].name = "Road"; d.types[0].polygonLayerId = d.types[1].polygonLayerId = 3;
  assert.equal(P.pclWrong(d, true).at, "pcl-type-1-layer");
  d.types = [];
  assert.equal(P.pclWrong(d, true).at, "pclAddType");
  d.name = " ";
  assert.equal(P.pclWrong(d, true).at, "pcl-name");
});

test("a load's part goes forwards only, and is not known while it is taken back", () => {
  const at = (status, done, total) => P.pclPart({ status, done, total });
  assert.equal(at("copying", 0, 0), null);
  assert.ok(at("copying", 40, 40) <= at("building", 0, 40));
  assert.equal(at("building", 40, 40), 1);
  assert.equal(at("undoing", 5, 40), null);
  assert.equal(P.pclRuns({ status: "undoing" }), true);
  assert.equal(P.pclRuns({ status: "done" }), false);
  assert.equal(P.pclRuns(null), false);
});

test("the state is that of the edits first, then of the errors", () => {
  assert.equal(P.pclState({ dirty: 1, errors: 2 }), "Has edits to validate");
  assert.equal(P.pclState({ dirty: 0, errors: 2 }), "Has errors");
  assert.equal(P.pclState({ dirty: 0, errors: 0 }), "Validated");
});
