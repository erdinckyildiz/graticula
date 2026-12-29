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
  // L2: the public case leads with who, and the layer's real sharing level is in the parenthesis.
  assert.deepEqual(L.lcBeyondNotice(beyond, "hosted/addresses", { sharing: "organization", mayManage: true }), {
    lead: "Anyone on the internet can get the addresses in hosted/addresses from this locator.",
    body: ["They can't open hosted/addresses, but they can search the locator and get each address and its location back.",
      "The layer is shared with this organization."],
  });
  assert.equal(L.lcBeyondSentence(beyond, "hosted/addresses", { sharing: "organization" }),
    "Anyone on the internet can get the addresses in hosted/addresses from this locator. They can't open hosted/addresses, "
    + "but they can search the locator and get each address and its location back. The layer is shared with this organization.");
});

test("an organization's locator over a private layer reaches the organization; a group the layer lacks is named", () => {
  assert.deepEqual(L.lcBeyond({ sharing: "organization", groups: [] }, { sharing: "private", groups: [] }), ["org"]);
  assert.deepEqual(L.lcBeyond({ sharing: "group", groups: ["survey", "gis"] }, { sharing: "group", groups: ["gis"] }),
    [{ group: "survey", sure: true }]);
  assert.deepEqual(L.lcBeyondNotice(["org"], "hosted/a", { sharing: "private", mayManage: true }), {
    lead: "This locator shows the addresses in a layer only you can open.",
    body: ["Members of this organization can't open hosted/a, but they can search the locator and get each address and its location back."],
  });
  assert.equal(L.lcBeyondNotice(["org"], "hosted/a", { sharing: "private", mayManage: false }).lead,
    "This locator shows the addresses in a layer only its owner can open.");
  assert.match(L.lcBeyondSentence([{ group: "survey", sure: true }], "hosted/a", { sharing: "group" }),
    /^This locator shows the addresses in a layer fewer people can open\. Members of the group “survey” can't open hosted\/a, but they can search .* The layer is shared with groups only\.$/);
  // On the layer's own page the notice names the locator.
  assert.equal(L.lcBeyondNotice(["org"], "hosted/a", { sharing: "private", mayManage: true }, "Ankara").lead,
    "Ankara shows the addresses in a layer only you can open.");
});

test("when the layer's groups are not named to the reader, a group is only possibly beyond it", () => {
  const beyond = L.lcBeyond({ sharing: "group", groups: ["survey"] }, { sharing: "group", groups: [], groupsUnnamed: 1 });
  assert.deepEqual(beyond, [{ group: "survey", sure: false }]);
  assert.match(L.lcBeyondSentence(beyond, "hosted/a", { sharing: "group" }), /may not be able to open hosted\/a, but they can search the locator/);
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

// The design review of 2026-12-09 (L3, L6).
test("L3: making the addresses public is asked with how many there are", () => {
  assert.equal(L.lcPublicQuestion("Ankara adresleri", [{ layer: "hosted/zz_adresler", points: 1234 }]),
    "Anyone on the internet will be able to search Ankara adresleri and get the 1,234 addresses in hosted/zz_adresler back, "
    + "with their locations, though they cannot open the layer itself.");
  assert.match(L.lcPublicQuestion("X", [{ layer: "hosted/a" }]), /and get every address in hosted\/a back/);
  // Consent names every layer that becomes findable, not the narrowest alone; two layers of one service are one name.
  assert.match(L.lcPublicQuestion("X", [{ layer: "hosted/a", points: 3 }, { layer: "hosted/b" }]), /get the addresses in hosted\/a and hosted\/b back/);
  assert.match(L.lcPublicQuestion("X", [{ layer: "hosted/a", points: 3 }, { layer: "hosted/a" }]), /get every address in hosted\/a back/);
});

test("L6: Edit fields tells a change of layer, mapping or title from none", () => {
  const start = { layer: "1", fields: { street: "sokak", houseNumber: "kapi" }, title: "A" };
  assert.equal(L.lcChanged(start, { layer: "1", fields: { street: "sokak", houseNumber: "kapi" }, title: "A" }), false);
  assert.equal(L.lcChanged(start, { layer: "1", fields: { street: "cadde", houseNumber: "kapi" }, title: "A" }), true);
  assert.equal(L.lcChanged(null, start), false, "not yet read: nothing to lose");
});

test("L6: each role's hint is an example value, not a field name", () => {
  const hints = Object.fromEntries(L.lcRoles.map(r => [r.role, r.hint]));
  assert.equal(hints.neighborhood, "Kavaklıdere Mah.");
  assert.equal(hints.district, "Çankaya");
  assert.equal(hints.city, "Ankara");
});

// ADR-380: a locator of street lines with house-number ranges.
const numbers = name => ({ name, type: "esriFieldTypeInteger" });

test("street line fields are guessed to their roles, whoever named them", () => {
  const roles = names => L.lcGuessRoles(names.map(numbers), true);
  assert.deepEqual(roles(["yol_adi", "sol_bas", "sol_son", "sag_bas", "sag_son", "mahalle", "ilce", "il"]), {
    street: "yol_adi", fromLeft: "sol_bas", toLeft: "sol_son", fromRight: "sag_bas", toRight: "sag_son", neighborhood: "mahalle", district: "ilce", city: "il",
  });
  const ends = { fromLeft: 1, toLeft: 2, fromRight: 3, toRight: 4 };
  for (const names of [["L_F_ADD", "L_T_ADD", "R_F_ADD", "R_T_ADD"], ["LFROMADD", "LTOADD", "RFROMADD", "RTOADD"], ["LFROMHN", "LTOHN", "RFROMHN", "RTOHN"],
    ["FromAddr_L", "ToAddr_L", "FromAddr_R", "ToAddr_R"], ["FRADDL", "TOADDL", "FRADDR", "TOADDR"], ["L_REFADDR", "L_NREFADDR", "R_REFADDR", "R_NREFADDR"],
    ["FROMLEFT", "TOLEFT", "FROMRIGHT", "TORIGHT"], ["left_from", "left_to", "right_from", "right_to"]]) {
    assert.deepEqual(roles(["FULLNAME", ...names]), { street: "FULLNAME", ...Object.fromEntries(Object.entries(ends).map(([role, at]) => [role, names[at - 1]])) }, names[0]);
  }
  assert.deepEqual(roles(["ST_NAME", "FromAddr_L", "ToAddr_L", "FromAddr_R", "ToAddr_R", "Parity_L", "Parity_R", "ZIP_L", "ZIP_R", "City_L", "City_R"]), {
    street: "ST_NAME", fromLeft: "FromAddr_L", toLeft: "ToAddr_L", fromRight: "FromAddr_R", toRight: "ToAddr_R",
    parityLeft: "Parity_L", parityRight: "Parity_R", postal: "ZIP_L", postalRight: "ZIP_R", city: "City_L", cityRight: "City_R",
  });
});

test("half a range, or a right side with no numbers of its own, is not guessed", () => {
  assert.deepEqual(L.lcGuessRoles(["name", "sol_bas", "zip_r"].map(text), true), { street: "name" });
});

test("a street mapping needs a name, whole ranges, and the right side's numbers before its places", () => {
  assert.equal(L.lcStreetProblem({}).role, "street");
  assert.equal(L.lcStreetProblem({ street: "s" }), null);
  assert.equal(L.lcStreetProblem({ street: "s", fromLeft: "a" }).role, "toLeft");
  assert.equal(L.lcStreetProblem({ street: "s", toRight: "a" }).role, "fromRight");
  assert.equal(L.lcStreetProblem({ street: "s", fromLeft: "a", toLeft: "b" }), null);
  assert.equal(L.lcStreetProblem({ street: "s", fromLeft: "a", toLeft: "b", cityRight: "c" }).role, "cityRight");
  assert.match(L.lcStreetProblem({ street: "s", fromLeft: "a", toLeft: "a" }).text, /two roles/);
});

test("the index line counts street lines and intersections only where there are some", () => {
  const at = { state: "ready", builtAt: "2026-12-29T10:00:00Z", buildMilliseconds: 5 };
  assert.match(L.lcIndexLine({ ...at, points: 1200, streets: 3 }), /^1,200 address points, 3 streets; built /);
  assert.match(L.lcIndexLine({ ...at, points: 0, streets: 3, segments: 5, intersections: 2 }), /^3 streets, 5 street lines, 2 intersections; built /);
  assert.match(L.lcIndexLine({ ...at, points: 2, streets: 3, segments: 5, intersections: 2 }), /^2 address points, 3 streets, 5 street lines, 2 intersections; built /);
});

test("of two source layers the notice is about the one fewer people can open", () => {
  const layers = [{ layer: "a", sharing: { sharing: "organization" } }, { layer: "b", sharing: { sharing: "private" } }];
  assert.equal(L.lcWorst({ sharing: "org", groups: [] }, layers).layer, "b");
  assert.equal(L.lcWorst({ sharing: "public", groups: [] }, layers).layer, "b");
  assert.equal(L.lcWorst({ sharing: "private", groups: [] }, layers), null);
});
