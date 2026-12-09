// New item › Locator (ADR-326 §5.7): which field a role is guessed to be from its name, Turkish and English; the rule a
// mapping is refused by before it is sent, which is the server's own; and what the try box says once a search answers.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const L = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "locator-studio.js"));

const text = name => ({ name, type: "esriFieldTypeString" });

test("Turkish field names are guessed to their roles, the dotless and dotted i alike", () => {
  const chosen = L.lcGuessRoles(["objectid", "KAPI_NO", "Sokak", "Mahalle", "İLÇE", "il", "posta_kodu", "bagimsiz"].map(text));
  assert.deepEqual(chosen, {
    houseNumber: "KAPI_NO", street: "Sokak", unit: "bagimsiz", neighborhood: "Mahalle", district: "İLÇE", city: "il", postal: "posta_kodu",
  });
});

test("English field names are guessed to their roles", () => {
  const chosen = L.lcGuessRoles(["AddNum", "StName", "Unit", "City", "ZIP", "FullAddress"].map(text));
  assert.deepEqual(chosen, { houseNumber: "AddNum", street: "StName", unit: "Unit", city: "City", postal: "ZIP", fullAddress: "FullAddress" });
});

test("a field is given to one role at most, and an unknown name to none", () => {
  assert.deepEqual(L.lcGuessRoles([text("address"), text("colour")]), { fullAddress: "address" });
});

test("only text and whole-number fields can fill a role", () => {
  const usable = L.lcUsableFields([
    { name: "a", type: "esriFieldTypeString" }, { name: "b", type: "esriFieldTypeInteger" }, { name: "c", type: "esriFieldTypeDouble" },
    { name: "d", type: "esriFieldTypeDate" }, { name: "e", type: "esriFieldTypeOID" }, { name: "f", type: "esriFieldTypeSmallInteger" },
  ]);
  assert.deepEqual(usable.map(f => f.name), ["a", "b", "f"]);
});

test("a mapping needs a street and a number, or a full address, and a field once — and names the role to go to", () => {
  assert.deepEqual(L.lcMappingProblem({ houseNumber: "no" }).role, "street");
  assert.match(L.lcMappingProblem({ houseNumber: "no" }).text, /street/);
  assert.deepEqual(L.lcMappingProblem({ street: "s" }).role, "houseNumber");
  assert.match(L.lcMappingProblem({ street: "s" }).text, /house number/);
  assert.equal(L.lcMappingProblem({ street: "s", houseNumber: "n" }), null);
  assert.equal(L.lcMappingProblem({ fullAddress: "adres" }), null);
  const twice = L.lcMappingProblem({ street: "s", houseNumber: "n", city: "s" });
  assert.equal(twice.role, "city");
  assert.match(twice.text, /'s' is chosen for two roles/);
});

test("only a point or multipoint layer can be a locator's source", () => {
  assert.equal(L.lcIsPointLayer({ geometryType: "esriGeometryPoint" }), true);
  assert.equal(L.lcIsPointLayer({ geometryType: "esriGeometryMultipoint" }), true);
  assert.equal(L.lcIsPointLayer({ geometryType: "esriGeometryPolygon" }), false);
  assert.equal(L.lcIsPointLayer(null), false);
});

test("the hit list reads the candidates with their scores, and the status says how many and the best", () => {
  const rows = L.lcHitRows({ candidates: [
    { address: "Lale Sokak 12", score: 96.8421, attributes: { Addr_type: "PointAddress", Status: "M" } },
    { address: "Lale Sokak", score: 60, attributes: { Addr_type: "StreetName", Status: "M" } },
  ] });
  assert.deepEqual(rows[0], { address: "Lale Sokak 12", score: "96.8", type: "Address point", status: "M" });
  assert.equal(rows[1].type, "Street");
  assert.equal(rows[1].score, "60.0");
  assert.equal(L.lcHitSentence(rows, "lale sk 12"), "2 candidates for “lale sk 12”; the best scores 96.8 of 100.");
  assert.equal(L.lcHitSentence([], "qqq"), "Nothing was found for “qqq”.");
  assert.match(L.lcHitSentence([{ score: "100.0", status: "T" }], "x"), /1 candidate .*100\.0 of 100, tied with another/);
});

test("who a locator is shared with is said in Content's words", () => {
  assert.equal(L.lcSharingLabel("public"), "Everyone (public)");
  assert.equal(L.lcSharingLabel("private"), "Owner only");
  assert.equal(L.lcSharingLabel(undefined), "Owner only");
});

test("Create says where the layer read is: still reading, failed with its cause, or none found", () => {
  assert.equal(L.lcLayerSentence("reading"), "Still reading your layers…");
  assert.equal(L.lcLayerSentence("failed", "403 Forbidden"), "Your layers could not be read: 403 Forbidden. Close this and try again.");
  assert.match(L.lcLayerSentence("none"), /^None of your layers holds points/);
  assert.equal(L.lcLayerSentence("ready"), null);
});

test("the layer listing's geometry type is enough to keep only point layers", () => {
  const rows = [{ name: "a", geometryType: "esriGeometryPoint" }, { name: "b", geometryType: "esriGeometryPolygon" }, { name: "c", geometryType: null }];
  assert.deepEqual(rows.filter(L.lcIsPointLayer).map(r => r.name), ["a"]);
});

// D-529: who may use a locator and may not open its source layer, which its item page and its share dialog say.
test("a locator shared no wider than its layer warns nobody", () => {
  assert.deepEqual(L.lcBeyond({ sharing: "private", groups: [] }, { sharing: "public", groups: [] }), []);
  assert.deepEqual(L.lcBeyond({ sharing: "organization", groups: [] }, { sharing: "organization", groups: [] }), []);
  assert.deepEqual(L.lcBeyond({ sharing: "group", groups: ["survey"] }, { sharing: "group", groups: ["survey", "gis"] }), []);
  // A group adds nobody to an organization's layer: its members read the layer already.
  assert.deepEqual(L.lcBeyond({ sharing: "private", groups: ["survey"] }, { sharing: "organization", groups: [] }), []);
  assert.equal(L.lcBeyondSentence([], "hosted/addresses"), "");
});

test("a public locator over an organization's layer reaches strangers and other organizations", () => {
  const beyond = L.lcBeyond({ sharing: "public", groups: [] }, { sharing: "organization", groups: [] });
  assert.deepEqual(beyond, ["anonymous", "otherorgs"]);
  assert.equal(L.lcBeyondSentence(beyond, "hosted/addresses"),
    "Shared more widely than its layer: anybody who is not signed in and members of the other organizations on this server "
    + "can use this locator but cannot open hosted/addresses. The locator answers them from its own index, so they can find "
    + "that layer's addresses one search at a time. Share the layer as widely, or share the locator less widely, if they should not.");
});

test("an organization's locator over a private layer reaches the organization; a group the layer lacks is named", () => {
  assert.deepEqual(L.lcBeyond({ sharing: "organization", groups: [] }, { sharing: "private", groups: [] }), ["org"]);
  assert.deepEqual(L.lcBeyond({ sharing: "group", groups: ["survey", "gis"] }, { sharing: "group", groups: ["gis"] }),
    [{ group: "survey", sure: true }]);
  assert.match(L.lcBeyondSentence([{ group: "survey", sure: true }], "hosted/a"), /^Shared more widely than its layer: members of the group “survey” can use/);
});

test("when the layer's groups are not named to the reader, a group is only possibly beyond it", () => {
  const beyond = L.lcBeyond({ sharing: "group", groups: ["survey"] }, { sharing: "group", groups: [], groupsUnnamed: 1 });
  assert.deepEqual(beyond, [{ group: "survey", sure: false }]);
  assert.match(L.lcBeyondSentence(beyond, "hosted/a"), /^Shared more widely than its layer: members of the group “survey” may be able to use this locator/);
});

test("on a server of one organization, nobody is said to be in another", () => {
  assert.deepEqual(L.lcBeyond({ sharing: "public", groups: [] }, { sharing: "organization", groups: [] }, false), ["anonymous"]);
  assert.deepEqual(L.lcBeyond({ sharing: "allorganizations", groups: [] }, { sharing: "organization", groups: [] }, false), []);
});

// D-528: Edit fields opens the New locator form on the layer the locator is built from.
test("the layer a locator is built from is found in the layer list by folder, service and index", () => {
  const layers = [
    { folder: "hosted", service: "parcels", layerIndex: 0 },
    { folder: "hosted", service: "addresses", layerIndex: 1 },
    { folder: null, service: "addresses", layerIndex: 1 },
  ];
  assert.equal(L.lcLayerIndexOf(layers, { folder: "hosted", service: "addresses", layer: 1 }), 1);
  assert.equal(L.lcLayerIndexOf(layers, { folder: null, service: "addresses", layer: 1 }), 2);
  assert.equal(L.lcLayerIndexOf(layers, { folder: "hosted", service: "addresses", layer: 0 }), -1);
  assert.equal(L.lcLayerIndexOf(layers, null), -1);
});
