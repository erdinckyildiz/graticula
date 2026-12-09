// FeatureSets for Studio's Arcade (ADR-320 condition 4, D-499): the SQL subset Filter and selections read, the
// FeatureSet functions a dashboard's data expressions use, and the fetch-then-rerun loop — over synthetic rows this
// file writes itself, never a customer's layer. Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const root = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const A = require(path.join(root, "arcade.js"));
const F = require(path.join(root, "arcade-featureset.js"));

// 24 sites: four kinds in turn, every third one closed — the same rows the night's fixture layer held.
const KINDS = ["Park", "School", "Clinic", "Library"];
const FIELDS = [["objectid", "esriFieldTypeOID"], ["site", "esriFieldTypeString"], ["kind", "esriFieldTypeString"],
  ["status", "esriFieldTypeString"], ["capacity", "esriFieldTypeInteger"], ["score", "esriFieldTypeDouble"],
  ["opened", "esriFieldTypeDate"]].map(([name, type]) => ({ name, type }));
const FEATURES = Array.from({ length: 24 }, (_, i) => ({ attributes: {
  objectid: i + 1, site: `Site ${String(i + 1).padStart(2, "0")}`, kind: KINDS[i % 4], status: i % 3 ? "open" : "closed",
  capacity: 20 + (i * 37) % 180, score: Math.round((1 + (i * 13 % 40) / 10) * 10) / 10, opened: 1640995200000 + i * 86400000 * 37 } }));

const LAYER = "var fs = FeatureSetByPortalItem(Portal('https://portal.example/portal'), '0123456789abcdef0123456789abcdef', 0, ['*'], false);\n";
const run = (body, layer = { fields: FIELDS, features: FEATURES }) => {
  const asked = [];
  return F.runDataExpression(A, LAYER + body, async r => { asked.push(r); return layer; }).then(out => ({ ...out, asked }));
};

// ------------------------------------------------------------------------------------------------- SQL

test("the SQL subset reads comparisons, IN, BETWEEN, LIKE, IS NULL, functions and @variables", () => {
  const row = { kind: "Clinic", capacity: 94, score: 3.6, note: null };
  const get = name => row[name];
  assert.equal(F.sqlTest("kind = 'Clinic' AND capacity > 50", get), true);
  assert.equal(F.sqlTest("kind IN ('Park', 'School')", get), false);
  assert.equal(F.sqlTest("capacity BETWEEN 0 AND 100", get), true);
  assert.equal(F.sqlTest("capacity NOT BETWEEN 0 AND 100", get), false);
  assert.equal(F.sqlTest("kind LIKE 'Cl%'", get), true);
  assert.equal(F.sqlTest("note IS NULL AND NOT (score < 3)", get), true);
  assert.equal(F.sqlTest("UPPER(kind) = 'CLINIC'", get), true);
  assert.equal(F.sqlTest("kind = @k", get, { k: "Clinic" }), true);
  assert.equal(F.sqlTest("kind = 'it''s'", () => "it's"), true);
  assert.equal(F.sqlTest("", get), true, "an empty where keeps every row");
});

test("a comparison with NULL is not true, as SQL's three-valued logic says", () => {
  assert.equal(F.sqlTest("note = 'x'", () => null), false);
  assert.equal(F.sqlTest("note <> 'x'", () => null), false);
});

// ------------------------------------------------------------------------------------------------- the functions

test("FeatureSetByPortalItem asks the caller for the layer once, then the script runs on what came back", async () => {
  const out = await run("return IIf(Count(fs) == 24, fs, null);");
  assert.equal(out.asked.length, 1);
  assert.equal(out.asked[0].itemId, "0123456789abcdef0123456789abcdef");
  assert.equal(Number(out.asked[0].layerId), 0);
  assert.equal(out.rows.length, 24);
  assert.equal(out.truncated, false);
});

test("Filter, GroupBy, OrderBy and Top answer what a grouped data expression expects", async () => {
  const out = await run(`var open = Filter(fs, "status = 'open'");
var byKind = GroupBy(open, ['kind'], [{ name: 'total', expression: 'capacity', statistic: 'SUM' },
  { name: 'sites', expression: '1', statistic: 'COUNT' }, { name: 'best', expression: 'score', statistic: 'MAX' }]);
return Top(OrderBy(byKind, 'total DESC'), 3);`);
  assert.deepEqual(out.rows.map(r => [r.kind, r.total, r.sites, r.best]),
    [["Library", 500, 4, 3.3], ["Clinic", 416, 4, 3.6], ["Park", 416, 4, 3.4]]);
  assert.deepEqual(out.fields.map(f => f.name), ["kind", "total", "sites", "best", "ROW__ID"]);
  assert.equal(out.fields.find(f => f.name === "sites").type, "esriFieldTypeInteger");
  assert.equal(out.fields.find(f => f.name === "ROW__ID").type, "esriFieldTypeOID");
});

test("Distinct answers each combination once, ordered by its values (INFERRED), with a ROW__ID", async () => {
  const out = await run("return Distinct(fs, ['kind', 'status']);");
  assert.equal(out.rows.length, 8);
  assert.deepEqual(out.rows[0], { kind: "Clinic", status: "closed", ROW__ID: 1 });
  assert.deepEqual(out.rows[7], { kind: "School", status: "open", ROW__ID: 8 });
});

test("Filter takes @variables from the script, and First, Sum, Average, Min and Max read a FeatureSet", async () => {
  const out = await run(`var k = 'Park';
var parks = Filter(fs, 'kind = @k');
var f = First(OrderBy(parks, 'capacity ASC'));
return FeatureSet(Text({ fields: [{ name: 'n', type: 'esriFieldTypeInteger' }, { name: 'low', type: 'esriFieldTypeString' },
  { name: 'sum', type: 'esriFieldTypeDouble' }, { name: 'avg', type: 'esriFieldTypeDouble' }, { name: 'max', type: 'esriFieldTypeDouble' }],
  geometryType: '', features: [{ attributes: { n: Count(parks), low: f.site, sum: Sum(parks, 'capacity'),
  avg: Average(parks, 'capacity'), max: Max(parks, 'score') } }] }));`);
  const parks = FEATURES.filter(f => f.attributes.kind === "Park").map(f => f.attributes);
  const sum = parks.reduce((t, p) => t + p.capacity, 0);
  const low = parks.slice().sort((a, b) => a.capacity - b.capacity)[0].site;
  assert.deepEqual(out.rows[0], { n: 6, low, sum, avg: sum / 6, max: Math.max(...parks.map(p => p.score)) });
});

test("FeatureSet takes a dictionary as well as its JSON text, and a for loop walks its features", async () => {
  const out = await F.runDataExpression(A, `var d = { fields: [{ name: 'k', type: 'esriFieldTypeString' }], geometryType: '',
  features: [{ attributes: { k: 'a' } }, { attributes: { k: 'b' } }] };
var seen = '';
for (var f in FeatureSet(d)) { seen += f.k; }
return FeatureSet({ fields: d.fields, geometryType: '', features: [{ attributes: { k: seen } }] });`, async () => { throw new Error("no layer"); });
  assert.deepEqual(out.rows, [{ k: "ab" }]);
});

test("a FeatureSet read from a capped layer says so through every function built on it", async () => {
  const out = await run("return GroupBy(fs, ['kind'], { name: 'n', expression: '1', statistic: 'COUNT' });",
    { fields: FIELDS, features: FEATURES.slice(0, 10), truncated: true });
  assert.equal(out.truncated, true);
  assert.equal(out.rows.reduce((t, r) => t + r.n, 0), 10);
});

test("a data expression that returns something other than a FeatureSet is refused with what it returned", async () => {
  await assert.rejects(run("return Count(fs);"), /returns a FeatureSet; this one returned a Number/);
});

test("without a caller to fetch layers — Studio's form engine — FeatureSetByPortalItem is refused as needing the network", () => {
  assert.throws(() => A.run(LAYER + "return Count(fs);", {}), e => e instanceof A.NotBuiltFunction && /FeatureSetByPortalItem/.test(e.message));
});

test("a GroupBy statistic Studio does not compute is refused by name", async () => {
  await assert.rejects(run("return GroupBy(fs, ['kind'], { name: 'x', expression: 'capacity', statistic: 'MEDIAN' });"), /MEDIAN/);
});
