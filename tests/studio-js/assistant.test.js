// Studio's assistant, ADR-346: what the panel draws from a conversation, and what the administrator's card sends.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const wwwroot = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const A = require(path.join(wwwroot, "assistant-studio.js"));
const S = require(path.join(wwwroot, "assistant-settings.js"));

test("the log shows the messages and a line for each tool used, declined or failed", () => {
  const items = A.asstItems([
    { role: "user", text: "make a tree form" },
    { role: "assistant", text: "Looking.", calls: [{ id: "a", name: "search_items" }, { id: "b", name: "create_form" }, { id: "c", name: "tb__buffer" }] },
    { role: "tool", results: [{ id: "a", text: "…", isError: false }, { id: "b", text: A.ASST_DECLINED, isError: true }, { id: "c", text: "no", isError: true }] },
    { role: "assistant", text: "All right." },
  ]);
  assert.deepEqual(items, [
    { kind: "user", text: "make a tree form" },
    { kind: "model", text: "Looking." },
    { kind: "used", name: "search_items", tool: "search items" },
    { kind: "declined", name: "create_form", tool: "create form" },
    { kind: "failed", name: "tb__buffer", tool: "tb › buffer" },
    { kind: "model", text: "All right." },
  ]);
  assert.equal(A.asstStepWords(items[2]), "Searched your content");
  assert.equal(A.asstStepWords(items[3]), "You declined: Make a form");
  assert.equal(A.asstStepWords(items[4]), "Tried: tb › buffer. It did not work.");
});

test("a waiting change is said in one sentence before its arguments", () => {
  assert.equal(A.asstChangeSummary({ name: "create_form", input: { title: "Trees", service: "hosted/trees", questions: [{ name: "photo", label: "Photo" }], publish: true } }),
    "A private form “Trees”, writing to hosted/trees, layer 0, with 1 question (Photo). It will be published to the layer.");
  assert.equal(A.asstChangeSummary({ name: "create_form", input: { title: "Trees", service: "hosted/trees", layer: 2 } }),
    "A private form “Trees”, writing to hosted/trees, layer 2, with a question for each of the layer's fields.");
  assert.equal(A.asstChangeSummary({ name: "create_web_map", input: { title: "Roads", layers: ["a/roads", "a/parcels/0"] } }),
    "A private web map “Roads” with 2 layers: a/roads, a/parcels/0, on an OpenStreetMap basemap.");
  assert.equal(A.asstChangeSummary({ name: "create_dashboard", input: { title: "Ops" } }), "A private dashboard “Ops”, empty.");
  assert.equal(A.asstChangeSummary({ name: "share_item", input: {} }), "");
});

test("a call that waits has no line yet, because nothing has answered it", () => {
  const items = A.asstItems([
    { role: "user", text: "go" },
    { role: "assistant", calls: [{ id: "b", name: "create_form" }] },
  ]);
  assert.deepEqual(items, [{ kind: "user", text: "go" }]);
});

test("only http and https addresses become links, without the sentence's last full stop", () => {
  assert.deepEqual(A.asstLinkParts("Made it: https://h/studio/#/item/1. Open it."), [
    { text: "Made it: " }, { text: "https://h/studio/#/item/1", href: "https://h/studio/#/item/1" }, { text: ". Open it." },
  ]);
  assert.deepEqual(A.asstLinkParts("javascript:alert(1) <b>x</b>"), [{ text: "javascript:alert(1) <b>x</b>" }]);
});

test("a waiting change's arguments are short and at most twelve", () => {
  const input = { title: "Trees", layer: { url: "x" } };
  for (let i = 0; i < 20; i++) input["k" + i] = "v".repeat(300);
  const lines = A.asstInputLines(input);
  assert.equal(lines.length, 12);
  assert.deepEqual(lines[0], ["title", "Trees"]);
  assert.deepEqual(lines[1], ["layer", '{"url":"x"}']);
  assert.equal(lines[2][1].length, 160);
});

test("the turn goes on only when every waiting change has an answer, and carries the answers given already", () => {
  const pending = [{ id: "a" }, { id: "b" }];
  assert.equal(A.asstAllDecided(pending, { a: true }), false);
  assert.equal(A.asstAllDecided(pending, { a: true, b: false }), true);
  const state = { conversation: [{ role: "user", text: "go" }], partial: [{ id: "x", text: "ok", isError: false }] };
  assert.deepEqual(A.asstTurnBody(state, null, { a: true }, true),
    { conversation: state.conversation, confirm: true, decisions: { a: true }, partial: state.partial });
  assert.deepEqual(A.asstTurnBody(state, "hi", null, false), { conversation: state.conversation, confirm: false, message: "hi" });
});

test("the card asks for a key unless one is kept for the same provider", () => {
  assert.deepEqual(S.asstSetCheck({ provider: "anthropic" }, null), { problem: "Enter the API key.", field: "key" });
  const held = { provider: "anthropic", keySet: true };
  assert.deepEqual(S.asstSetCheck({ provider: "anthropic", model: "" }, held).body, { provider: "anthropic", model: null, admin: false });
  // A kept Anthropic key is not OpenAI's.
  assert.equal(S.asstSetCheck({ provider: "openai", model: "m" }, held).field, "key");
});

test("OpenAI needs a model, because Graticula names none of its own", () => {
  assert.equal(S.asstSetCheck({ provider: "openai", key: "sk-x" }, null).field, "model");
  assert.deepEqual(S.asstSetCheck({ provider: "openai", key: " sk-x ", model: "m1", admin: true }, null).body,
    { provider: "openai", model: "m1", admin: true, key: "sk-x" });
});

test("the card says a subscription is not a key, and where the data goes", () => {
  assert.match(S.asstSetKeyWords(null, "openai"), /subscription is not an API key/);
  assert.match(S.asstSetKeyWords({ provider: "anthropic", keySet: true, keyEnds: "abcd" }, "anthropic"), /ending in abcd/);
  assert.match(S.asstSetOutWords("anthropic"), /sent to Anthropic \(Claude\) under your organization's account/);
  assert.equal(S.asstSetStateWords({ provider: "off" }), "Off. Members do not see an assistant.");
  assert.match(S.asstSetStateWords({ provider: "anthropic", keySet: true, modelInUse: "claude-opus-5-5" }), /^On: /);
});
