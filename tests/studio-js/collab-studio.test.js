// The pure half of the distributed collaborations page — ADR-372.
const test = require("node:test");
const assert = require("node:assert/strict");
const C = require("../../src/Graticula.Host/wwwroot/collab-studio.js");

test("a guest waits until its response is imported, and a problem is said before anything else is", () => {
  assert.equal(C.clbStanding({ role: "guest", state: "pending", problem: "x" }).say, "Waiting for the host");
  assert.equal(C.clbStanding({ role: "guest", state: "active", problem: "x", lastSyncFailureCount: 2 }).say, "Cannot reach the host");
  assert.equal(C.clbStanding({ role: "host", state: "active", lastSyncFailureCount: 1 }).say, "Synchronization has problems");
  assert.equal(C.clbStanding({ role: "host", state: "active", lastSyncFailureCount: 0 }).act, false);
  assert.equal(C.clbStanding({ role: "host", state: "active", participantsCount: 1 }).say, "Nobody has joined yet");
  assert.equal(C.clbStanding({ role: "guest", state: "ended", ended: "removed", problem: "x" }).say, "Ended by the host");
});

test("the links of a workspace are one list that says which have a group", () => {
  const links = C.clbLinks({ participantGroupLinks: [{ portalId: "a" }], participantsWithoutGroupLinks: [{ portalId: "b" }] });
  assert.deepEqual(links.map(l => [l.portalId, l.linked]), [["a", true], ["b", false]]);
  assert.deepEqual(C.clbLinks({}), []);
});

test("how a side sends is said only of a side that sends", () => {
  assert.equal(C.clbSends({ accessMode: "receive", config: {} }), "");
  assert.equal(C.clbSends({ accessMode: "send", config: {} }), "Feature layers as references");
  assert.equal(C.clbSends({ accessMode: "send", config: { copyFeatureServiceData: true } }), "Feature layers as copies");
  assert.equal(C.clbSends({ accessMode: "sendAndReceive", config: { copyFeatureServiceData: true, enableFeatureServiceBidirectionalSync: true } }), "Feature layers as copies, edits both ways");
});

test("a group is chosen before anything is saved, and a schedule has a first time", () => {
  assert.equal(C.clbWrongLink({ portalGroupId: "", when: "now" }).at, "clbGroup");
  assert.equal(C.clbWrongLink({ portalGroupId: "g", when: "schedule", startTime: NaN }).at, "clbStart");
  assert.equal(C.clbWrongLink({ portalGroupId: "g", when: "schedule", startTime: 5 }), null);
});

test("an address is an https origin, whatever was pasted", () => {
  assert.equal(C.clbAddress(" maps.example.com/studio/ "), "https://maps.example.com");
  assert.equal(C.clbAddress("https://maps.example.com:8443/x?y"), "https://maps.example.com:8443");
  assert.equal(C.clbAddress("https://maps"), "https://maps");
  for (const bad of ["", "http://maps.example.com", "maps", "https://"]) assert.equal(C.clbAddress(bad), null);
});

test("what became of an item is one phrase for its action and its form", () => {
  assert.equal(C.clbDid({ action: "added", sentAs: "copy" }), "Added as a copy");
  assert.equal(C.clbDid({ action: "failed", sentAs: "" }), "Could not be synchronized");
});

test("a refusal is told apart from what another program said of its reason", () => {
  assert.deepEqual(C.clbParts("The host at https://a.example:8443 could not be reached: no: route"), ["The host at https://a.example:8443 could not be reached.", "no: route"]);
  assert.deepEqual(C.clbParts("3 of 40 rows were refused here. The first: Field x."), ["3 of 40 rows were refused here.", "Field x."]);
  assert.deepEqual(C.clbParts("There is no such invitation."), ["There is no such invitation.", ""]);
});

/** What only a program that builds its own requests can be told: Studio sends none of these. */
const API_ONLY = [
  "'{0}' is not an access mode. It is send, receive or sendAndReceive.", "A guest sets when a workspace is synchronized; the host asks for one with Sync.",
  "A guest that accepted an invitation has a response to export, and the host does not.", "Say the access in at least one workspace of this collaboration.",
  "Say what the organization may do in at least one workspace of this collaboration.", "Send a token to change a collaboration from another site.",
  "Send the file as {0}.", "This is another organization's id.", "This is set by the organization it is about.",
  "startTime is a range in milliseconds, such as [1790272517797 TO 1790272845263].", "{0} is a JSON object.", "{0} is a whole number from {1} to {2}.",
  'filter is a field, a colon and a term in double quotation marks, such as name:"Fire". The fields are name and description.',
  '{0} is an array such as [{"workspace id": "sendAndReceive"}].', "{0} is longer than {1} characters.", "{0} is required.", "{0} is true or false.",
  // Parts of a sentence, which clbParts takes apart.
  "The address", "no reason given.", "The host at {0} could not be reached: {1}", "{0} of {1} rows were refused here. The first: ",
];

test("every sentence the server refuses with is one this page knows, in every language", () => {
  const sentences = require("./collab-refusals.js")().filter(s => !API_ONLY.includes(s));
  assert.ok(sentences.length > 60);
  // Since ADR-383 the same code packs a group's content, whose sentences the page shows as they come: those are in the catalogue.
  for (const language of ["tr", "de", "es", "hi", "ar"]) {
    const words = require(`../../src/Graticula.Host/wwwroot/locales/${language}.json`);
    assert.deepEqual(sentences.filter(s => !C.CLB_SAID.includes(s) && !(words.words || words)[s]), [], language);
    assert.deepEqual(C.CLB_SAID.filter(s => !(words.words || words)[s]), [], language);
  }
});
