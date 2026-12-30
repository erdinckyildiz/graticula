// Studio's stream services headless (ADR-324): a schema from a template or a layer, the definition POSTed to
// /content/streams, the sample curl (which never carries a token), the subscribe address and the reading of one pushed
// message. Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const S = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "stream-core.js"));

const layer = {
  geometryType: "esriGeometryPoint",
  fields: [
    { name: "objectid", type: "esriFieldTypeOID" },
    { name: "globalid", type: "esriFieldTypeGlobalID" },
    { name: "label", type: "esriFieldTypeString", alias: "Label" },
    { name: "vehicle_id", type: "esriFieldTypeString", nullable: false },
    { name: "reading", type: "esriFieldTypeInteger" },
    { name: "photo", type: "esriFieldTypeBlob" },
    { name: "seen", type: "esriFieldTypeDate" },
  ],
};

test("a layer's schema keeps the fields a stream carries, names what it left out, and guesses the track", () => {
  const schema = S.fromLayer(layer);
  assert.equal(schema.geometryType, "esriGeometryPoint");
  assert.deepEqual(schema.fields.map(f => f.name), ["label", "vehicle_id", "reading", "seen"]);
  assert.deepEqual(schema.left, ["photo"]);
  assert.equal(schema.trackIdField, "vehicle_id");
  assert.equal(schema.startTimeField, "seen");
  assert.deepEqual(S.trackChoices(schema.fields), ["label", "vehicle_id", "reading"]);
});

test("a layer with no field named like a track offers its first text field, and a geometry a stream cannot carry is null", () => {
  const schema = S.fromLayer({ geometryType: "esriGeometryEnvelope", fields: [{ name: "n", type: "esriFieldTypeInteger" }, { name: "who", type: "esriFieldTypeString" }] });
  assert.equal(schema.trackIdField, "who");
  assert.equal(schema.geometryType, null);
  assert.ok(S.problems(S.definition({ title: "x", schema, trackIdField: "who" })).includes("The layer's geometry is not one a stream carries."));
});

test("the definition is what POST /content/streams takes, with the track field never nullable and latest when asked", () => {
  const schema = S.fromLayer(layer);
  const body = S.definition({ title: "  Buses ", schema, trackIdField: "label", latest: { service: "hosted/buses", layer: 0 } });
  assert.equal(body.title, "Buses");
  assert.equal(body.wkid, 4326);
  assert.equal(body.trackIdField, "label");
  assert.equal(body.startTimeField, "seen");
  assert.equal(body.fields.find(f => f.name === "label").nullable, false);
  assert.equal(body.fields.find(f => f.name === "reading").nullable, true);
  assert.deepEqual(body.latest, { service: "hosted/buses", layer: 0 });
  assert.deepEqual(S.problems(body), []);
  assert.equal(S.definition({ title: "t", schema, trackIdField: "label" }).latest, undefined);
});

test("what is wrong is said before anything is sent", () => {
  const schema = { geometryType: "esriGeometryPoint", fields: S.TEMPLATES.vehicles.fields, startTimeField: null };
  assert.deepEqual(S.problems(S.definition({ title: " ", schema, trackIdField: "track_id" })), ["Give the stream a title."]);
  assert.deepEqual(S.problems(S.definition({ title: "t", schema, trackIdField: "" })), ["Choose the field that names each track."]);
  assert.deepEqual(S.problems(S.definition({ title: "t", schema, trackIdField: "nope" })), ["Choose the field that names each track."]);
});

test("every template is a definition the screen can send as it is", () => {
  for (const [key, t] of Object.entries(S.TEMPLATES)) {
    const body = S.definition({ title: key, schema: t, trackIdField: t.trackIdField });
    assert.deepEqual(S.problems(body), [], key);
    assert.ok(body.fields.every(f => S.FIELD_TYPES.includes(f.type)), key);
  }
});

test("the sample curl POSTs one observation of the stream's own fields, with $TOKEN and never a token", () => {
  const service = {
    geometryType: "esriGeometryPoint", objectIdField: "objectid",
    fields: [{ name: "objectid", type: "esriFieldTypeOID" }, { name: "track_id", type: "esriFieldTypeString" },
      { name: "speed", type: "esriFieldTypeDouble" }, { name: "observed", type: "esriFieldTypeDate" }, { name: "note", type: "esriFieldTypeString" }],
    streamUrls: [{ transport: "ws", urls: ["wss://h/ws/services/hosted/abc/StreamServer"], token: "SECRET-TOKEN" }],
  };
  const text = S.curl("https://h/rest/services/hosted/abc/StreamServer/broadcast", service);
  assert.ok(text.startsWith("curl -X POST 'https://h/rest/services/hosted/abc/StreamServer/broadcast'"));
  assert.ok(text.includes('Authorization: Bearer $TOKEN'));
  assert.ok(!text.includes("SECRET-TOKEN"));
  const json = JSON.parse(text.split("\n")[3].replace(/^ {2}-d '/, "").replace(/'$/, ""));
  assert.deepEqual(json.geometry, { x: 29, y: 41 });
  assert.deepEqual(Object.keys(json.attributes), ["track_id", "speed", "observed", "note"]);
  assert.equal(typeof json.attributes.speed, "number");
  assert.equal(typeof json.attributes.observed, "number");
});

test("a single quote in the sample survives the shell", () => {
  assert.equal(S.shellQuote("it's"), `'it'"'"'s'`);
});

test("the subscribe address asks for Web Mercator and carries the page's token only when it has one", () => {
  const service = { streamUrls: [{ transport: "ws", urls: ["wss://h/ws/services/hosted/abc/StreamServer"] }] };
  assert.equal(S.socketUrl(service, null), "wss://h/ws/services/hosted/abc/StreamServer/subscribe?outSR=3857");
  assert.equal(S.socketUrl(service, "t k"), "wss://h/ws/services/hosted/abc/StreamServer/subscribe?outSR=3857&token=t+k");
  assert.equal(S.socketUrl({ streamUrls: [] }, null), null);
});

test("a pushed message is an observation, a filter's answer, or nothing", () => {
  const point = S.readMessage('{"geometry":{"x":1,"y":2},"attributes":{"objectid":7,"track_id":"bus-1"}}', "track_id");
  assert.deepEqual([point.track, point.x, point.y], ["bus-1", 1, 2]);
  const line = S.readMessage('{"geometry":{"paths":[[[0,0],[1,1]]]},"attributes":{"track_id":5}}', "track_id");
  assert.equal(line.track, "5");
  assert.equal(line.x, null);
  assert.ok(line.geometry.paths);
  assert.deepEqual(S.readMessage('{"filter":{"where":"a > 1"},"error":null}', "track_id"), { filter: { where: "a > 1" }, error: null });
  assert.equal(S.readMessage("not json", "track_id"), null);
  assert.equal(S.readMessage('{"geometry":{"x":1,"y":2}}', "track_id"), null);
});

test("the track list is the latest twelve, newest first, says how many more, and calls a minute's silence quiet", () => {
  const heard = new Map();
  for (let i = 0; i < 15; i++) heard.set(`t${i}`, 1000 * i);
  heard.delete("t0");
  heard.set("t0", 100000);
  const { rows, more } = S.trackRows(heard, 100000, 12);
  assert.equal(rows.length, 12);
  assert.equal(more, 3);
  assert.equal(rows[0].track, "t0");
  assert.equal(rows[0].quiet, false);
  assert.equal(rows[1].track, "t14");
  assert.equal(rows[1].quiet, true); // heard 86 s before now
  assert.ok(rows.at(-1).quiet);
  assert.deepEqual(S.trackRows(new Map(), 0), { rows: [], more: 0 });
});

test("the server's answers end the feed and a dropped line is tried again, waiting longer each time", () => {
  for (const code of [4401, 4404, 4400]) assert.ok(S.isFinalClose(code), code);
  for (const code of [1000, 1001, 1006, 1008, 1011]) assert.ok(!S.isFinalClose(code), code);
  assert.equal(S.FINAL_CLOSES[4401], "private");
  const waits = [];
  let wait = 2;
  for (let i = 0; i < 6; i++) { waits.push(wait); wait = S.nextDelay(wait); }
  assert.deepEqual(waits, [2, 4, 8, 16, 30, 30]);
});

test("the list holds its order while the reader is in it, and the chosen track is row 1", () => {
  const heard = new Map();
  for (let i = 0; i < 20; i++) heard.set(`t${i}`, new Date(1000 + i));
  const now = 2000;
  const free = S.listRows(heard, now, 12);
  assert.deepEqual(free.rows.map(r => r.track).slice(0, 3), ["t19", "t18", "t17"]);
  assert.equal(free.more, 8);
  const chosen = S.listRows(heard, now, 12, "t2");
  assert.equal(chosen.rows[0].track, "t2");
  assert.equal(chosen.rows.length, 12);
  assert.equal(chosen.rows[1].track, "t19");
  // Held: t5 heard again does not move it, and no shown row leaves however busy the stream is.
  const shown = chosen.rows.map(r => r.track);
  heard.delete("t5"); heard.set("t5", new Date(3000));
  heard.delete("t9"); heard.set("t9", new Date(3001));
  const held = S.listRows(heard, 4000, 12, "t2", shown);
  assert.deepEqual(held.rows.map(r => r.track), shown);
  assert.equal(held.more, 8);
  // Choosing a shown row while held moves it to the top and drops nothing.
  const picked = S.listRows(heard, 4000, 12, "t17", shown);
  assert.equal(picked.rows[0].track, "t17");
  assert.equal(picked.rows.length, 12);
  assert.deepEqual(new Set(picked.rows.map(r => r.track)), new Set(shown));
});

test("after 1001 or 1006 the service's root tells a deleted stream from a restart", () => {
  for (const code of [1001, 1006]) assert.ok(S.askAfterClose(code), code);
  for (const code of [1000, 1008, 1011, 4401]) assert.ok(!S.askAfterClose(code), code);
  assert.equal(S.afterGoingAway(200, { name: "Buses" }), "retry");
  assert.equal(S.afterGoingAway(null, null), "retry");          // the request failed: the server is down
  assert.equal(S.afterGoingAway(502, null), "retry");           // a proxy in front of a restarting server
  assert.equal(S.afterGoingAway(404, { error: { code: 404, message: "Not found" } }), "deleted");
  assert.equal(S.afterGoingAway(200, { error: { code: 404, message: "Not found" } }), "deleted");
  assert.equal(S.afterGoingAway(400, { error: { code: 400, message: "Service Buses/StreamServer does not exist." } }), "deleted");
  assert.equal(S.afterGoingAway(403, { error: { code: 403, message: "Not authorised" } }), "missing");
  assert.equal(S.afterGoingAway(401, { error: { code: 499, message: "Token Required",
    details: ["… one that does not exist answers 404 …"] } }), "private");
});

test("a schema from what an address answered keeps its reference and maps the names it changed", () => {
  const got = { geometryType: "esriGeometryPoint", wkid: 3857, trackIdField: "Arac_No", startTimeField: null,
    fields: [{ name: "Arac_No", type: "esriFieldTypeString", from: "Araç No" }, { name: "speed", type: "esriFieldTypeDouble", from: "speed" }] };
  const body = S.definition({ title: "t", schema: S.fromFeed(got), trackIdField: "Arac_No" });
  assert.equal(body.wkid, 3857);
  assert.deepEqual(body.fields.map(f => [f.name, f.alias, f.nullable]), [["Arac_No", "Araç No", false], ["speed", "speed", true]]);
  assert.deepEqual(S.feedMap(got), { Arac_No: "Araç No" });
});
