// A form's geometry and FeatureSets in Studio's Arcade (D-476): the planar geometry functions of arcade.js, and $layer,
// $map, FeatureSetByName, FeatureSetById and FeatureSetByRelationshipName from arcade-featureset.js, lent by the caller
// and evaluated again once fetched (form-info.js). The examples are the function reference's
// (developers.arcgis.com/arcade/function-reference/geometry_functions/, featureset_functions/) and Field Maps' own
// "ZIP code from an intersecting layer" (doc.arcgis.com/en/field-maps/latest/prepare-maps/configure-the-form.htm).
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const W = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const A = require(path.join(W, "arcade.js"));
const FS = require(path.join(W, "arcade-featureset.js"));
const FI = require(path.join(W, "form-info.js"));

const SR = { wkid: 102100, latestWkid: 3857 };
const square = (x, y, size) => ({ rings: [[[x, y], [x, y + size], [x + size, y + size], [x + size, y], [x, y]]], spatialReference: SR });
const point = (x, y) => ({ x, y, spatialReference: SR });
const feature = (geometry, attributes = {}, schema = null) => new A.ArcFeature(new A.ArcDict(attributes), geometry ? new A.ArcGeometry(geometry) : null, true, schema);
const run = (source, profile = {}, options = {}) => A.evaluate(source, profile, { zone: "UTC", ...options });

test("Area and Length are planar, in the spatial reference's unit or the one asked for", () => {
  const $feature = feature(square(0, 0, 100));
  assert.equal(run("Area($feature)", { $feature }), 10000);
  assert.equal(run("Area($feature, 'hectares')", { $feature }), 1);
  assert.equal(run("Area($feature, 'square-kilometers')", { $feature }), 0.01);
  assert.equal(run("Length($feature)", { $feature }), 400);
  assert.equal(run("Length($feature, 'kilometers')", { $feature }), 0.4);
  // A hole is taken away: an outer ring clockwise, the hole counter-clockwise, as ArcGIS writes them.
  const holed = feature({ rings: [square(0, 0, 100).rings[0], [[25, 25], [75, 25], [75, 75], [25, 75], [25, 25]]], spatialReference: SR });
  assert.equal(run("Area($feature)", { $feature: holed }), 7500);
  assert.equal(run("Length(Geometry({paths: [[[0,0],[3,4],[3,10]]], spatialReference: {wkid: 3857}}))"), 11);
  assert.equal(run("Area(Geometry({x: 1, y: 2}))"), 0);
});

test("a missing geometry answers null or false, a unit that is not one and a geographic geometry are refused", () => {
  const empty = feature(null);
  assert.equal(run("Area($feature, 'square-meters')", { $feature: empty }), null);
  assert.equal(run("Intersects($feature, $feature)", { $feature: empty }), false);
  assert.throws(() => run("Area($feature, 'furlongs')", { $feature: feature(square(0, 0, 1)) }), /'furlongs' is not a unit/);
  assert.throws(() => run("Area($feature, 109404)", { $feature: feature(square(0, 0, 1)) }), /numeric unit code/);
  const degrees = feature({ ...square(0, 0, 1), spatialReference: { wkid: 4326 } });
  assert.equal(run("Area($feature)", { $feature: degrees }), 1); // square degrees, as the planar measure is
  assert.throws(() => run("Area($feature, 'square-meters')", { $feature: degrees }), /geographic spatial reference/);
});

test("Distance, Intersects, Disjoint, Contains and Within", () => {
  const profile = { $feature: feature(point(150, 50)), $parcel: feature(square(0, 0, 100)) };
  assert.equal(run("Distance($feature, $parcel)", profile), 50);
  assert.equal(run("Distance($feature, $parcel, 'kilometers')", profile), 0.05);
  assert.equal(run("Intersects($feature, $parcel)", profile), false);
  assert.equal(run("Disjoint($feature, $parcel)", profile), true);
  const inside = { $feature: feature(point(50, 50)), $parcel: feature(square(0, 0, 100)) };
  assert.equal(run("Intersects($parcel, $feature)", inside), true);
  assert.equal(run("Contains($parcel, $feature)", inside), true);
  assert.equal(run("Within($feature, $parcel)", inside), true);
  assert.equal(run("Distance($feature, $parcel)", inside), 0);
  // On the boundary only: intersects, not contained (ArcGIS's rule).
  const edge = { $feature: feature(point(0, 50)), $parcel: feature(square(0, 0, 100)) };
  assert.equal(run("Intersects($feature, $parcel)", edge), true);
  assert.equal(run("Contains($parcel, $feature)", edge), false);
  // Two squares that overlap, one inside the other, one apart.
  const a = feature(square(0, 0, 100));
  assert.equal(run("Intersects($a, $b)", { $a: a, $b: feature(square(50, 50, 100)) }), true);
  assert.equal(run("Contains($a, $b)", { $a: a, $b: feature(square(50, 50, 100)) }), false);
  assert.equal(run("Contains($a, $b)", { $a: a, $b: feature(square(10, 10, 20)) }), true);
  assert.equal(run("Intersects($a, $b)", { $a: a, $b: feature(square(200, 0, 10)) }), false);
  // A line across a square intersects it without a vertex inside.
  assert.equal(run("Intersects($a, Geometry({paths: [[[-10, 50], [110, 50]]]}))", { $a: a }), true);
});

test("Buffer makes a circle around a point, and refuses a line or a polygon by name", () => {
  const $feature = feature(point(0, 0));
  const ring = run("Buffer($feature, 10, 'meters')", { $feature }).json.rings[0];
  assert.equal(ring.length, 65);
  for (const [x, y] of ring) assert.ok(Math.abs(Math.hypot(x, y) - 10) < 1e-9);
  // Its area is a 64-sided polygon's, within half a percent of the circle's.
  const area = run("Area(Buffer($feature, 10))", { $feature });
  assert.ok(Math.abs(area - Math.PI * 100) / (Math.PI * 100) < 0.005, String(area));
  assert.equal(run("Contains(Buffer($feature, 10), Geometry({x: 3, y: 4}))", { $feature }), true);
  assert.equal(run("Contains(Buffer($feature, 1, 'kilometers'), Geometry({x: 999, y: 0}))", { $feature }), true);
  assert.throws(() => run("Buffer($feature, 10)", { $feature: feature(square(0, 0, 1)) }),
    error => error instanceof A.NotBuiltFunction && /Buffer is not built in Studio's form engine for a line, a polygon/.test(error.message));
});

// ---- FeatureSets

const parcels = {
  fields: [{ name: "OBJECTID", type: "esriFieldTypeOID" }, { name: "ZIP_CODE", type: "esriFieldTypeString" }],
  geometryType: "esriGeometryPolygon",
  features: [
    { attributes: { OBJECTID: 1, ZIP_CODE: "92373" }, geometry: square(0, 0, 100) },
    { attributes: { OBJECTID: 2, ZIP_CODE: "92374" }, geometry: square(100, 0, 100) },
  ],
};

/** A lender with the parcels as the map's layer "Redlands parcels", counting what it was asked for. */
function lender(extra = {}) {
  const asked = [];
  const source = request => {
    asked.push(request);
    if (request.kind === "map" && request.title === "Redlands parcels") return parcels;
    return extra[request.kind] || null;
  };
  return { asked, source };
}

const ZIP = 'var parcels_FS = Intersects($feature, FeatureSetByName($map,"Redlands parcels")); '
  + "if (Count(parcels_FS) == 1) { return Text(First(parcels_FS).ZIP_CODE); }";

test("Field Maps' ZIP code example answers when the map's layer is lent", () => {
  const { source } = lender();
  const profile = { ...FS.formProfile(source, A.UTC), $feature: feature(point(150, 50)) };
  assert.equal(run(ZIP, profile, { featureSets: source }), "92374");
  // Outside both parcels: no answer.
  assert.equal(run(ZIP, { ...profile, $feature: feature(point(500, 50)) }, { featureSets: source }), null);
});

test("a layer not lent yet is named, not answered: FeatureSetNeeded carries the request", () => {
  const source = () => null;
  const profile = { ...FS.formProfile(source, A.UTC), $feature: feature(point(150, 50)) };
  assert.throws(() => run(ZIP, profile, { featureSets: source }), error => {
    assert.equal(error.name, "FeatureSetNeeded");
    assert.deepEqual(error.request, { kind: "map", title: "Redlands parcels", fields: ["*"], geometry: true });
    return true;
  });
  // FeatureSetById names the map's layer by its id.
  assert.throws(() => run("Count(FeatureSetById($map, 'parcels-1', ['ZIP_CODE'], false))", profile, { featureSets: source }),
    error => error.name === "FeatureSetNeeded" && error.request.id === "parcels-1" && error.request.geometry === false);
});

test("$layer is the edited layer, and the fields asked for are the ones kept", () => {
  const { source } = lender({ layer: parcels });
  const profile = { ...FS.formProfile(source, A.UTC), $feature: feature(point(1, 1)) };
  assert.equal(run("Count($layer)", profile, { featureSets: source }), 2);
  assert.equal(run("Max($layer, 'OBJECTID')", profile, { featureSets: source }), 2);
  assert.equal(run("TypeOf($map)", profile, { featureSets: source }), "FeatureSetCollection");
  assert.deepEqual(run("var names = []; for (var f in FeatureSetByName($map, 'Redlands parcels', ['ZIP_CODE'])) { Push(names, f.ZIP_CODE) } names",
    profile, { featureSets: source }), ["92373", "92374"]);
});

test("FeatureSetByRelationshipName asks for the feature's related records, and a new feature has none", () => {
  const inspections = { fields: [{ name: "OBJECTID", type: "esriFieldTypeOID" }, { name: "result", type: "esriFieldTypeString" }],
    features: [{ attributes: { OBJECTID: 7, result: "pass" } }, { attributes: { OBJECTID: 8, result: "fail" } }] };
  const asked = [];
  const source = request => { asked.push(request); return request.kind === "related" ? inspections : null; };
  const schema = { objectIdField: "OBJECTID", fields: [{ name: "OBJECTID", type: "esriFieldTypeOID" }] };
  const saved = feature(point(0, 0), { OBJECTID: 41 }, schema);
  assert.equal(run("Count(FeatureSetByRelationshipName($feature, 'inspections'))", { $feature: saved }, { featureSets: source }), 2);
  assert.deepEqual(asked[0], { kind: "related", name: "inspections", objectId: 41, fields: ["*"], geometry: true });
  const fresh = feature(point(0, 0), { OBJECTID: null }, schema);
  assert.equal(run("Count(FeatureSetByRelationshipName($feature, 'inspections'))", { $feature: fresh }, { featureSets: source }), 0);
});

test("Contains and Within with a FeatureSet answer the features that meet the geometry", () => {
  const { source } = lender();
  const profile = { ...FS.formProfile(source, A.UTC), $feature: feature(point(50, 50)) };
  assert.equal(run("First(Within($feature, FeatureSetByName($map, 'Redlands parcels'))).ZIP_CODE", profile, { featureSets: source }), "92373");
  assert.equal(run("Count(Contains(Buffer($feature, 1000), FeatureSetByName($map, 'Redlands parcels')))", profile, { featureSets: source }), 2);
});

test("without a lender the FeatureSet functions are refused by name, as before", () => {
  assert.throws(() => run("FeatureSetByName($map, 'x')", {}), /'\$map' is not available in Studio's form engine/);
});

// ---- the form, evaluated, pending, then answered

const form = {
  formElements: [
    { type: "field", fieldName: "zip", editableExpression: "expr/system/false", valueExpression: "zip" },
    { type: "field", fieldName: "area_m2", editableExpression: "expr/system/false", valueExpression: "area" },
  ],
  expressionInfos: [
    { name: "expr/system/false", expression: "false", returnType: "boolean" },
    { name: "zip", expression: ZIP },
    { name: "area", expression: "Round(Area(Buffer($feature, 10)), 0)" },
  ],
};
const fields = [{ name: "zip", type: "esriFieldTypeString", nullable: true, editable: true, length: 10 },
  { name: "area_m2", type: "esriFieldTypeDouble", nullable: true, editable: true }];

test("a form whose expression reads a layer not fetched yet: pending with no error, named in needed, then answered", () => {
  const kept = new Map();
  const featureSets = request => kept.get(FS.formRequestKey(request)) || null;
  const context = { fields, values: { zip: null, area_m2: null }, editType: "INSERT", geometry: point(150, 50), featureSets };
  const first = FI.evaluate(form, context);
  assert.equal(first.values.zip, null);
  assert.equal(first.byField.get("zip").pending, true);
  assert.deepEqual(first.errors, []);
  assert.equal(first.needed.length, 1);
  assert.equal(first.needed[0].title, "Redlands parcels");
  // The geometry expression needed nothing.
  assert.equal(first.values.area_m2, 314); // a 64-sided polygon of radius 10

  kept.set(FS.formRequestKey(first.needed[0]), parcels);
  const second = FI.evaluate(form, { ...context, values: first.values });
  assert.equal(second.values.zip, "92374");
  assert.deepEqual(second.needed, []);
});

test("a layer that could not be read makes the expression fail with the reason, beside its element", () => {
  const featureSets = () => ({ error: "403 Forbidden" });
  const result = FI.evaluate(form, { fields, values: {}, editType: "INSERT", geometry: point(150, 50), featureSets });
  assert.match(result.byField.get("zip").errors.valueExpression, /could not be read: 403 Forbidden/);
  assert.deepEqual(result.needed, []);
});
