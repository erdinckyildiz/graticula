// Organization › General › AI clients (MCP), ADR-341 §5.7: the body the switch sends and what the card says.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const M = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "mcp-settings.js"));

test("the body sends edit and administration only while the switch is on", () => {
  assert.deepEqual(M.mcpSetBody(true, true, false), { enabled: true, edit: true, admin: false });
  assert.deepEqual(M.mcpSetBody(true, false, true), { enabled: true, edit: false, admin: true });
  // Off forgets the tiers, as the server does: a box left ticked under a closed switch is not sent as wanted.
  assert.deepEqual(M.mcpSetBody(false, true, true), { enabled: false, edit: false, admin: false });
});

test("the state names the tiers offered, read always first", () => {
  assert.equal(M.mcpSetStateWords({ enabled: false }), "Off. AI clients are refused at the endpoint.");
  assert.equal(M.mcpSetStateWords(null), "Off. AI clients are refused at the endpoint.");
  assert.equal(M.mcpSetStateWords({ enabled: true }), "On, offering read tools.");
  assert.equal(M.mcpSetStateWords({ enabled: true, edit: true }), "On, offering read and edit tools.");
  assert.equal(M.mcpSetStateWords({ enabled: true, admin: true }), "On, offering read and administration tools.");
  assert.equal(M.mcpSetStateWords({ enabled: true, edit: true, admin: true }), "On, offering read, edit and administration tools.");
  assert.equal(M.mcpSetSaved({ enabled: true }), "Saved. On, offering read tools.");
});

test("the tools are counted by tier, and an unknown tier is not counted", () => {
  const counts = M.mcpSetCounts([
    { name: "whoami", tier: "read" }, { name: "query_features", tier: "read" },
    { name: "apply_edits", tier: "edit" }, { name: "x", tier: "other" }, null,
  ]);
  assert.deepEqual(counts, { read: 2, edit: 1, admin: 0 });
  assert.deepEqual(M.mcpSetCounts(undefined), { read: 0, edit: 0, admin: 0 });
  assert.equal(M.mcpSetToolsWord(1), "1 tool");
  assert.equal(M.mcpSetToolsWord(8), "8 tools");
});

test("the switch and the state line are drawn from one answer, so they cannot disagree", () => {
  assert.deepEqual(M.mcpSetView({ enabled: true, edit: true }),
    { on: true, edit: true, admin: false, tiersHidden: false, state: "On, offering read and edit tools." });
  // Off hides the tiers and unticks them, whatever the answer carried.
  assert.deepEqual(M.mcpSetView({ enabled: false, edit: true, admin: true }),
    { on: false, edit: false, admin: false, tiersHidden: true, state: "Off. AI clients are refused at the endpoint." });
});

test("a save that fails and cannot be re-read shows the last good answer, not the click", () => {
  const last = { enabled: true, edit: false, admin: false };
  // Offline: the PUT and the re-read both failed.
  assert.equal(M.mcpSetAfterFailure(null, last), last);
  assert.deepEqual(M.mcpSetView(M.mcpSetAfterFailure(null, last)).on, true);
  // The re-read worked: what the server holds now wins over what was last seen.
  const now = { enabled: false };
  assert.equal(M.mcpSetAfterFailure(now, last), now);
  // Nothing ever read: nothing to draw.
  assert.equal(M.mcpSetAfterFailure(null, null), null);
});

test("a request that never reached the server is said plainly; an HTTP refusal keeps the server's words", () => {
  assert.equal(M.mcpSetFailure(new TypeError("Failed to fetch")),
    "Not saved. The server could not be reached; the switch is as it was. Try again.");
  const refused = Object.assign(new Error("You need the Manage server privilege."), { status: 403 });
  assert.equal(M.mcpSetFailure(refused), "Not saved: You need the Manage server privilege.");
});
