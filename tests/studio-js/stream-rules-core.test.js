/* What a stream does with what it receives, the part with no page in it — ADR-381. */
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const R = require("../../src/Graticula.Host/wwwroot/stream-rules-core.js");

const definition = { geometryType: "esriGeometryPoint", wkid: 4326, trackIdField: "id", fields: [
  { name: "id", type: "esriFieldTypeString", alias: "Id" }, { name: "speed", type: "esriFieldTypeDouble" }, { name: "Track", type: "esriFieldTypeString" }] };

test("seconds are said in the largest unit that says them whole", () => {
  assert.deepEqual(R.span(90), { n: 90, unit: "seconds" });
  assert.deepEqual(R.span(120), { n: 2, unit: "minutes" });
  assert.deepEqual(R.span(7200), { n: 2, unit: "hours" });
  for (const s of [10, 60, 90, 3600, 86400]) { const { n, unit } = R.span(s); assert.equal(R.seconds(n, unit), s); }
});

test("the rules are said a sentence each, and none says nothing", () => {
  assert.deepEqual(R.summary({}), []);
  assert.deepEqual(R.summary({
    feed: { url: "https://a.example/x?k={secret}", everySeconds: 60 }, keep: "speed > 1", alerts: [{}, {}], calculate: [{}],
    history: { layer: { service: "hosted/h", layer: 0 }, days: 30 } }),
  ["Reads a.example every minute.", "Computes 1 field.", "Keeps only observations where speed > 1.", "Raises 2 alerts.", "Keeps 30 days of history in h."]);
  assert.deepEqual(R.summary({ feed: { url: "wss://a.example/x" } }), ["Listens to a.example."]);
});

test("a feed's last read is said, and a failure is one", () => {
  const time = () => "12:00", feed = { url: "https://a.example/" };
  assert.equal(R.feedSays(null, {}, time), null);
  assert.equal(R.feedSays(feed, {}, time).text, "Not read yet.");
  assert.deepEqual(R.feedSays(feed, { at: 1, error: "It answered 404." }, time), { text: "The last read, at 12:00, failed.", why: "It answered 404.", bad: true });
  assert.deepEqual(R.feedSays(feed, { at: 1, read: 6, sent: 5, skipped: 0 }, time), { text: "Read at 12:00. Entries: 6. Sent on: 5.", bad: false });
  assert.equal(R.feedSays(feed, { at: 1, read: 2, sent: 0, skipped: 2, reason: "No position." }, time).bad, true);
});

test("what is missing is found where it is missing", () => {
  assert.deepEqual(R.missing({}), []);
  const at = rules => R.missing(rules).map(m => [m.part, m.row, m.field].join("/"));
  assert.deepEqual(at({ feed: { url: "x", everySeconds: 1, xField: "a" } }), ["feed//url", "feed//every", "feed//yField"]);
  assert.deepEqual(at({ feed: { url: "wss://x/y" } }), []);
  assert.deepEqual(at({ alerts: [{ name: "a", when: "enter" }, { name: "A", when: "idle" }, { when: "match" }, { name: "s", when: "silent", minutes: 5 }] }),
    ["alerts/0/service", "alerts/1/name", "alerts/1/metres", "alerts/1/minutes", "alerts/2/name", "alerts/2/where"]);
  assert.deepEqual(at({ history: { days: 0 } }), ["history//service", "history//days"]);
});

test("every kind of alert is offered, asked for and said", () => {
  for (const [when] of R.KINDS) assert.match(R.alertSays({ when, track: "bus 1", area: "East" }), /^bus 1 .*\.$/);
  assert.equal(R.asks("enter").minutes, false);
  assert.equal(R.asks("silent").where, false);
});

test("a history's layer has the stream's fields, and an alert's has its own before them", () => {
  assert.deepEqual(R.newLayer("h", definition, false).layers[0].fields.map(f => f.name), ["id", "speed", "Track"]);
  assert.deepEqual(R.newLayer("h", definition, true).layers[0].fields.map(f => f.name), ["alert", "alert_kind", "track", "area", "raised_at", "id", "speed"]);
});

test("a new layer's name is one a service may have and nobody has", () => {
  assert.equal(R.layerName("Otobüs konumları", "history", []), "Otobus_konumlari_history");
  assert.equal(R.layerName("Buses", "alerts", ["hosted/buses_alerts", "hosted/Buses_alerts_2"]), "Buses_alerts_3");
  assert.equal(R.layerName("巴士", "history", []), "stream_history");
  assert.equal(R.layerName("7 buses", "history", []), "stream_7_buses_history");
});

test("an alert whose newest tried delivery failed is said once, and one that has been delivered since is not", () => {
  const rows = [
    { name: "Hook", delivery: "waiting", attempts: 0 }, { name: "Hook", delivery: "waiting", attempts: 2, error: "It answered 500." }, { name: "Hook", delivery: "failed", attempts: 6, error: "old" },
    { name: "Mended", delivery: "sent" }, { name: "Mended", delivery: "failed", error: "old" }, { name: "Quiet" },
  ];
  assert.deepEqual(R.failing(rows), [{ name: "Hook", given: false, why: "It answered 500." }]);
  assert.equal(R.pending("+Buses_history"), true);
  assert.equal(R.pending("hosted/Buses_history"), false);
});
