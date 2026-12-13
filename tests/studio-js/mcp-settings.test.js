// Organization › Settings › AI assistants › AI clients (MCP), ADR-341 §5.7: the body the switch sends and what the card says.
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
  assert.equal(M.mcpSetStateWords({ enabled: true }), "On, offering read only tools.");
  assert.equal(M.mcpSetStateWords({ enabled: true, edit: true }), "On, offering read and edit tools.");
  assert.equal(M.mcpSetStateWords({ enabled: true, admin: true }), "On, offering read and administration tools.");
  assert.equal(M.mcpSetStateWords({ enabled: true, edit: true, admin: true }), "On, offering read, edit and administration tools.");
  assert.equal(M.mcpSetSaved({ enabled: true }), "Saved. On, offering read only tools.");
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

test("sign-in switches are sent as wanted only while the whole switch and sign-in are on", () => {
  assert.deepEqual(M.mcpSetSignInBody(true, true, true, true), { signIn: true, registerDynamic: true, registerMetadata: true });
  assert.deepEqual(M.mcpSetSignInBody(true, false, true, true), { signIn: false, registerDynamic: false, registerMetadata: false });
  assert.deepEqual(M.mcpSetSignInBody(false, true, true, true), { signIn: false, registerDynamic: false, registerMetadata: false });
  assert.deepEqual(M.mcpSetSignInBody(true, true, false, true), { signIn: true, registerDynamic: false, registerMetadata: true });
});

test("the registration pair is offered only under sign-in", () => {
  assert.equal(M.mcpSetSignInView(null).signInHidden, true);
  const off = M.mcpSetSignInView({ enabled: true, signIn: false, registerDynamic: true });
  assert.equal(off.registerHidden, true);
  assert.equal(off.dynamic, false);
  const on = M.mcpSetSignInView({ enabled: true, signIn: true, registerDynamic: true, registerMetadata: false });
  assert.equal(on.registerHidden, false);
  assert.equal(on.dynamic, true);
  assert.equal(on.metadata, false);
});

test("the state line says nothing of sign-in until it is on, then says how clients may arrive", () => {
  assert.equal(M.mcpSetSignInWords({ enabled: true, signIn: false }), "");
  assert.match(M.mcpSetSignInWords({ enabled: true, signIn: true }), /registered here/);
  assert.match(M.mcpSetSignInWords({ enabled: true, signIn: true, registerDynamic: true, registerMetadata: true }), /register themselves and connectors may identify themselves by a web address/);
  assert.match(M.mcpSetStateWords({ enabled: true, edit: false, admin: false, signIn: true }), /Remote connectors can sign in/);
});

test("an app row says where the app came from", () => {
  const day = x => `on ${x}`;
  assert.match(M.mcpSetAppOrigin({ builtin: true }, day), /registered with this server/);
  assert.match(M.mcpSetAppOrigin({ kind: "dynamic", createdAt: "d1" }, day), /itself on d1 — nobody here/);
  assert.match(M.mcpSetAppOrigin({ kind: "metadata", fetchedAt: "d2" }, day), /web address, read on d2/);
  assert.match(M.mcpSetAppOrigin({ kind: "registered", createdAt: "d3" }, day), /Registered on d3/);
});
