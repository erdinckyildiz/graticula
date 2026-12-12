// A dashboard's data expression pushed down to the layer's own queries (D-536): Filter as the query's where, GroupBy
// over plain fields as one statistics query, Count as returnCountOnly — over the whole layer, not its first
// RECORD_CAP records. The "server" below is this file's own, answering the three query shapes over synthetic rows.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const root = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const A = require(path.join(root, "arcade.js"));
const F = require(path.join(root, "arcade-featureset.js"));

const FIELDS = [{ name: "objectid", type: "esriFieldTypeOID" }, { name: "kind", type: "esriFieldTypeString" },
  { name: "capacity", type: "esriFieldTypeInteger" }];
// 12,000 rows: more than the cap, so a read of features is cut short and a pushed-down query is not.
const ROWS = Array.from({ length: 12000 }, (_, i) => ({ objectid: i + 1, kind: ["Park", "School", "Clinic"][i % 3], capacity: i % 100 }));

/** A layer's query, as the dashboard's fetcher asks it: where, statistics, a count, or features capped. */
async function server(request) {
  const where = request.where || "1=1";
  const rows = ROWS.filter(r => F.sqlTest(where, name => r[name]));
  if (request.countOnly) return { fields: FIELDS, features: [], count: rows.length, truncated: false };
  if (request.statistics) {
    const groups = new Map();
    for (const r of rows) {
      const key = JSON.stringify(request.statistics.groupBy.map(g => r[g]));
      if (!groups.has(key)) groups.set(key, []);
      groups.get(key).push(r);
    }
    const features = [...groups].map(([key, members]) => {
      const attributes = Object.fromEntries(request.statistics.groupBy.map((g, i) => [g, JSON.parse(key)[i]]));
      for (const s of request.statistics.outStatistics) {
        const values = members.map(m => m[s.onStatisticField || "objectid"]);
        attributes[s.outStatisticFieldName] = s.statisticType === "count" ? values.length
          : s.statisticType === "sum" ? values.reduce((a, b) => a + b, 0) : s.statisticType === "max" ? Math.max(...values) : null;
      }
      return { attributes };
    });
    return { fields: FIELDS, features, truncated: false };
  }
  return { fields: FIELDS, features: rows.slice(0, F.RECORD_CAP).map(attributes => ({ attributes })), truncated: rows.length > F.RECORD_CAP };
}

const LAYER = "var fs = FeatureSetByPortalItem(Portal('https://portal.example/portal'), '0123456789abcdef0123456789abcdef', 0, ['*'], false);\n";
const run = (body, pushDown = true) => {
  const asked = [];
  return F.runDataExpression(A, LAYER + body, async r => { asked.push(r); return server(r); }, { pushDown }).then(out => ({ ...out, asked }));
};

test("GroupBy over plain fields is one statistics query over every feature, and the answer is not partial", async () => {
  const out = await run("return GroupBy(Filter(fs, \"capacity >= 50\"), ['kind'], [{ name: 'n', expression: '1', statistic: 'COUNT' }, { name: 'total', expression: 'capacity', statistic: 'SUM' }]);");
  assert.equal(out.asked.length, 1);
  assert.equal(out.asked[0].where, "capacity >= 50");
  assert.deepEqual(out.asked[0].statistics.groupBy, ["kind"]);
  assert.deepEqual(out.rows.map(r => [r.kind, r.n, r.ROW__ID]), [["Clinic", 2000, 1], ["Park", 2000, 2], ["School", 2000, 3]]);
  assert.equal(out.rows[0].total, ROWS.filter(r => r.kind === "Clinic" && r.capacity >= 50).reduce((a, r) => a + r.capacity, 0));
  assert.equal(out.truncated, false);
});

test("the same script without push-down reads the first 5,000 records and says so", async () => {
  const out = await run("return GroupBy(fs, ['kind'], [{ name: 'n', expression: '1', statistic: 'COUNT' }]);", false);
  assert.equal(out.rows.reduce((a, r) => a + r.n, 0), F.RECORD_CAP);
  assert.equal(out.truncated, true);
});

test("Count is the layer's own count, and Filter's where goes to the query that reads features", async () => {
  const counted = await run("var n = Count(Filter(fs, \"kind = 'Park'\")); return FeatureSet({ fields: [{ name: 'n', type: 'esriFieldTypeInteger' }], features: [{ attributes: { n: n } }] });");
  assert.equal(counted.rows[0].n, 4000);
  assert.equal(counted.asked[0].countOnly, true);
  const read = await run("return OrderBy(Filter(Filter(fs, \"kind = 'Park'\"), 'capacity > 90'), 'objectid DESC');");
  assert.equal(read.asked[0].where, "(kind = 'Park') AND (capacity > 90)");
  assert.equal(read.rows.length, ROWS.filter(r => r.kind === "Park" && r.capacity > 90).length);
  assert.equal(read.truncated, false);
});

test("a statistic over an expression runs in the page, after a Filter with a number variable became the where", async () => {
  const out = await run("var least = 95; var f = Filter(fs, 'capacity > @least'); return GroupBy(f, ['kind'], [{ name: 'twice', expression: 'capacity * 2', statistic: 'MAX' }]);");
  assert.equal(out.asked.length, 1);
  assert.equal(out.asked[0].statistics, undefined);
  // D-536: the variable is written as its value, so the where reaches the layer and the cap applies after it.
  assert.equal(out.asked[0].where, "capacity > 95");
  assert.deepEqual(out.rows.map(r => r.twice), [198, 198, 198]);
  assert.equal(out.truncated, false);
});

test("a Filter naming variables of text or number becomes the query's where, the values written as literals", async () => {
  const out = await run("var wanted = \"Park\"; var least = 90; return Filter(fs, \"kind = @wanted AND capacity >= @least\");");
  assert.equal(out.asked.length, 1);
  assert.equal(out.asked[0].where, "kind = 'Park' AND capacity >= 90");
  assert.equal(out.rows.length, ROWS.filter(r => r.kind === "Park" && r.capacity >= 90).length);
  assert.equal(out.truncated, false);
});

test("a text variable's quote is doubled, and an @ inside a quoted text is left alone", async () => {
  const out = await run("var who = \"O'Brien\"; return Filter(fs, \"kind = @who OR kind = 'mail@example.com'\");");
  assert.equal(out.asked[0].where, "kind = 'O''Brien' OR kind = 'mail@example.com'");
  assert.equal(out.rows.length, 0);
});

test("a Filter naming a date or an undefined variable still runs in the page", async () => {
  const out = await run("var since = Date(2020, 0, 1); return Filter(fs, \"capacity >= @since\");");
  assert.ok(out.asked.every(r => !String(r.where || "").includes("@")));
  assert.equal(out.asked[0].where, null);
  assert.equal(out.truncated, true);
});
