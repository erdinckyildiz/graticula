"use strict";
// The pure half of the linear referencing screen (ADR-378 §5.9): the set-up that is edited, what is refused, and what is sent.
const test = require("node:test");
const assert = require("node:assert/strict");
const lnr = require("../../src/Graticula.Host/wwwroot/lrs-studio.js");

const pipeline = {
  name: "Hatlar", description: "d", preventsConflicts: true,
  networks: [
    { id: 1, layerId: 4, name: "Mühendislik", unit: "Meters", precision: 2, gap: "SteppingIncrement", gapOffset: 100, supportsLines: true, makesRouteIds: false, routeIdSeparator: "-",
      routeIdFields: [{ name: "district", length: 2, padding: "0", place: "Left" }, { name: "road", length: 0, padding: " ", place: "None" }], remeasuresOnCartoRealign: true,
      dominance: [{ name: "class", fields: ["roadclass"], eventLayerId: 6, greater: false, numeric: true, exceptions: ["7", "9"] }] },
    { id: 2, layerId: 5, name: "Sürekli", unit: "Miles", precision: 3, gap: "AddingEuclideanDistance", gapOffset: 0, derivedFrom: 1, routeIdFields: [], dominance: [] }],
  events: [{ layerId: 6, name: "Sınıf", networkId: 1, isLine: true, spans: true, storesRouteName: true, referentUnit: "Feet", hasStation: true, hasDerived: true,
    rules: { Calibrate: "Move", CartoRealign: "HonorReferentLocation" } }],
  intersections: [{ layerId: 8, name: "Kesişim", networkId: 1, routeField: "linename", heightTolerance: 2, with: [{ layerId: 4, nameField: "routename", separator: " & " }, { layerId: 30, nameField: "ad", separator: "/" }] }],
};

test("a set-up that is read and sent again says the same", () => {
  const draft = lnr.lnrDraft(pipeline);
  assert.equal(lnr.lnrWrong(draft, false), null);
  const sent = lnr.lnrSend(draft, false);
  const [engineering, continuous] = sent.networks;
  assert.deepEqual([engineering.id, engineering.supportsLines, engineering.gap, engineering.gapOffset, engineering.routeIdSeparator], [1, true, "SteppingIncrement", 100, "-"]);
  assert.deepEqual(engineering.routeIdFields, pipeline.networks[0].routeIdFields);
  assert.deepEqual(engineering.dominance, [{ name: "class", fields: ["roadclass"], event: "Sınıf", greater: false, numeric: true, exceptions: ["7", "9"] }]);
  assert.deepEqual([continuous.id, continuous.derivedFrom, continuous.makesRouteIds], [2, "Mühendislik", false]);
  assert.deepEqual(sent.events[0].rules, { Calibrate: "Move", CartoRealign: "HonorReferentLocation" });
  assert.deepEqual([sent.events[0].layerId, sent.events[0].network, sent.events[0].spans, sent.events[0].hasDerived], [6, "Mühendislik", true, true]);
  assert.deepEqual(sent.intersections[0].with, [{ network: "Mühendislik", nameField: "routename", separator: " & " }, { layerId: 30, nameField: "ad", separator: "/" }]);
  assert.equal("wkid" in sent, false);
});

test("a network keeps its layers when it is renamed", () => {
  const draft = lnr.lnrDraft(pipeline);
  draft.networks[0].name = "Yeni ad";
  const sent = lnr.lnrSend(draft, false);
  assert.deepEqual([sent.networks[1].derivedFrom, sent.events[0].network, sent.intersections[0].network, sent.intersections[0].with[0].network], ["Yeni ad", "Yeni ad", "Yeni ad", "Yeni ad"]);
});

test("the usual rule is not sent, and neither is what a network without lines cannot have", () => {
  const draft = lnr.lnrDraft(null, "Yollar");
  const event = lnr.lnrNewEvent(draft.networks[0].key);
  Object.assign(event, { name: "Kazalar", spans: true, hasDerived: true, rules: { Calibrate: "StayPut", Retire: "Move", CartoRealign: "HonorReferentLocation" } });
  draft.events.push(event);
  const meeting = lnr.lnrNewMeeting(draft.networks[0].key);
  Object.assign(meeting, { name: "Kavşak", routeField: "linename" });
  draft.intersections.push(meeting);
  draft.wkid = "5254";
  const sent = lnr.lnrSend(draft, true);
  assert.equal(sent.wkid, 5254);
  assert.deepEqual([sent.events[0].spans, sent.events[0].hasDerived, sent.events[0].rules], [false, false, { Retire: "Move" }]);
  assert.equal(sent.intersections[0].routeField, "routename");
});

test("what is not right is said at its control", () => {
  const at = (change, needsWkid = false) => { const d = lnr.lnrDraft(pipeline); change(d); return lnr.lnrWrong(d, needsWkid)?.at; };
  const key = d => d.networks[0].key;
  assert.equal(at(d => { d.name = " "; }), "lnr-name");
  assert.equal(at(() => {}, true), "lnr-wkid");
  assert.equal(at(d => { d.networks = []; }), "lnrAddNetwork");
  let k;
  assert.equal(at(d => { k = d.networks[1].key; d.networks[1].name = "MÜHENDISLIK".replaceAll("I", "i"); }), `lnr-net-${k}-name`);
  assert.equal(at(d => { k = d.networks[1].key; d.networks[0].kind = "plain"; }), `lnr-net-${k}-from`);
  assert.equal(at(d => { k = key(d); d.networks[0].precision = "2,5"; }), `lnr-net-${k}-precision`);
  assert.equal(at(d => { k = key(d); d.networks[0].gapOffset = "0"; }), `lnr-net-${k}-gapOffset`);
  assert.equal(at(d => { k = key(d); d.networks[0].parts[0].name = "1st"; }), `lnr-net-${k}-part-0-name`);
  assert.equal(at(d => { k = key(d); d.networks[0].parts[1].name = "District"; }), `lnr-net-${k}-part-1-name`);
  assert.equal(at(d => { k = key(d); d.networks[0].parts[0].padding = "00"; }), `lnr-net-${k}-part-0-padding`);
  assert.equal(at(d => { k = key(d); d.networks[0].dominance[0].fields = " , "; }), `lnr-net-${k}-win-0-fields`);
  assert.equal(at(d => { k = d.events[0].key; d.events[0].name = "Kesişim"; d.intersections = []; d.networks[1].name = "Kesişim"; }), `lnr-event-${k}-name`);
});

test("what a set-up leaves out is named", () => {
  const draft = lnr.lnrDraft(pipeline);
  draft.networks.pop();
  draft.events = [];
  assert.deepEqual(lnr.lnrGone(pipeline, draft), ["Sürekli", "Sınıf"]);
  assert.deepEqual(lnr.lnrGone(null, draft), []);
});

test("fields are guessed by name, numbers read with a comma, places written latitude first", () => {
  const fields = [{ name: "yol_no", alias: "Route ID" }, { name: "FROM_M", alias: "" }];
  assert.equal(lnr.lnrGuess(fields, "routeid"), "yol_no");
  assert.equal(lnr.lnrGuess(fields, "frommeasure", "fromm"), "FROM_M");
  assert.equal(lnr.lnrGuess(fields, "tom"), "");
  assert.deepEqual([lnr.lnrNumber("11,5"), lnr.lnrNumber(""), lnr.lnrNumber("1e999"), lnr.lnrNumber("x")], [11.5, null, null, null]);
  assert.equal(lnr.lnrPlace(27.1, 38.4), "38.400000, 27.100000");
});

test("a set-up made again on its layers keeps what its routes were measured with", () => {
  const counts = Object.fromEntries(pipeline.networks.map(n => [n.layerId, 4]));
  const draft = lnr.lnrAgainDraft(pipeline, counts, "x");
  assert.deepEqual(draft.networks.map(n => [n.name, n.kept, "id" in n, "layerId" in n]), pipeline.networks.map(n => [n.name, 4, false, false]));
  assert.ok(draft.events.every(e => e.kept && !("layerId" in e)));
  assert.deepEqual(lnr.lnrSend(draft, false).networks.map(n => n.unit), pipeline.networks.map(n => n.unit));
});

test("a new network takes the route IDs that the data has, and an empty field of one is asked for by its name", () => {
  assert.equal(lnr.lnrNewNetwork().ids, "given");
  const draft = lnr.lnrDraft(null, "Yollar");
  Object.assign(draft.networks[0], { ids: "parts", parts: [{ name: "", length: 0, padding: " ", place: "None" }] });
  assert.equal(lnr.lnrWrong(draft, false).say, "Give the field a name.");
});
