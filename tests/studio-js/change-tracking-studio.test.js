// Settings › Feature layer › Change tracking (D-470, ADR-311 §5.2): the capabilities the switch sends through
// updateDefinition, and what the page says about the switch from the two documents it reads.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const C = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "change-tracking-studio.js"));

test("turning on adds ChangeTracking to what the administration document said, and keeps the rest", () => {
  assert.equal(C.ctkCapabilities("Query,Create,Update,Delete,Editing", true), "Query,Create,Update,Delete,Editing,ChangeTracking");
  // Sync stays: its absence would leave sync as it is, but sending what was read is the honest round trip.
  assert.equal(C.ctkCapabilities("Query,Update,Editing,Sync", true), "Query,Update,Editing,Sync,ChangeTracking");
  // Already on: named once, not twice.
  assert.equal(C.ctkCapabilities("Query,ChangeTracking", true), "Query,ChangeTracking");
});

test("turning off takes ChangeTracking out, in any case and with spaces, and leaves Query", () => {
  assert.equal(C.ctkCapabilities("Query,Create,Editing,ChangeTracking", false), "Query,Create,Editing");
  assert.equal(C.ctkCapabilities("Query, changetracking ,Update", false), "Query,Update");
  // A string without Query still sends it: the server always offers it, and an empty string reads as nothing chosen.
  assert.equal(C.ctkCapabilities("", false), "Query");
  assert.equal(C.ctkCapabilities(undefined, true), "Query,ChangeTracking");
});

test("the state is the owner's switch from the admin document and the offer from the service document", () => {
  const off = C.ctkState({ capabilities: "Query,Editing" }, { capabilities: "Query" });
  assert.deepEqual(off, { on: false, offered: false, stalled: false });
  assert.equal(C.ctkStateWords(off), "Off");
  assert.equal(C.ctkButtonWords(off), "Turn on");

  const on = C.ctkState({ capabilities: "Query,ChangeTracking" }, { capabilities: "Query,ChangeTracking" });
  assert.deepEqual(on, { on: true, offered: true, stalled: false });
  assert.equal(C.ctkStateWords(on), "On");
  assert.equal(C.ctkButtonName(on), "Turn off change tracking");
  assert.equal(C.ctkButtonName(off), "Turn on change tracking");
  assert.equal(C.ctkStalledWords(on), "");
  assert.equal(C.ctkButtonWords(on), "Turn off");
});

test("on but not offered, because a layer stopped keeping its history, is said, with what to do", () => {
  const stalled = C.ctkState({ capabilities: "Query,ChangeTracking" }, { capabilities: "Query" });
  assert.equal(stalled.stalled, true);
  assert.equal(C.ctkStateWords(stalled), "On", "a word, so the button does not move");
  assert.match(C.ctkStalledWords(stalled), /Turn Keep history on/);
  // The button still turns it off: the switch is on.
  assert.equal(C.ctkButtonWords(stalled), "Turn off");
});

test("what is said after a change names what changed, and that turning off keeps the history", () => {
  assert.equal(C.ctkDoneSentence({ on: false, offered: false, stalled: false }), "Change tracking is off.");
  assert.equal(C.ctkDoneSentence({ on: true, offered: true, stalled: false }), "Change tracking is on.");
});

test("a document that is missing or has no capabilities reads as off, not as an error", () => {
  assert.deepEqual(C.ctkState(null, undefined), { on: false, offered: false, stalled: false });
  assert.equal(C.ctkNames("Query,ChangeTrackingX"), false);
});
