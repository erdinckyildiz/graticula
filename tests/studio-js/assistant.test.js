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
    { kind: "used", name: "search_items", tool: "search items", input: undefined, id: "a", result: "…" },
    { kind: "declined", name: "create_form", tool: "create form", input: undefined, id: "b", result: A.ASST_DECLINED },
    { kind: "failed", name: "tb__buffer", tool: "tb › buffer", input: undefined, id: "c", result: "no" },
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

test("a turn carries the screen and the place, and leaves out an empty screen and Studio's own place", () => {
  const state = { conversation: [] };
  assert.deepEqual(A.asstTurnBody(state, "hi", null, true, { item: "abc" }, "map"),
    { conversation: [], confirm: true, message: "hi", context: { item: "abc" }, place: "map" });
  assert.deepEqual(A.asstTurnBody(state, "hi", null, true, {}, "chat"), { conversation: [], confirm: true, message: "hi" });
});

test("Studio's screen names the item, map or service its address opens", () => {
  assert.deepEqual(A.asstStudioContext("#/item/9f8e7d", "Trees · Graticula"), { screen: "Trees", item: "9f8e7d" });
  assert.deepEqual(A.asstStudioContext("#/item/9f8e7d/design", "Form"), { screen: "Form", item: "9f8e7d", designing: true });
  assert.deepEqual(A.asstStudioContext("#/service/hosted/parcels", "Parcels"), { screen: "Parcels", service: "hosted/parcels" });
  assert.deepEqual(A.asstStudioContext("#/content", "Content"), { screen: "Content", page: "content" });
  assert.deepEqual(A.asstStudioContext("/studio/item/9f8e7d", "Trees"), { screen: "Trees", item: "9f8e7d" });
  assert.deepEqual(A.asstStudioContext("/studio/content", "Content"), { screen: "Content", page: "content" });
});

test("the empty panel offers what fits the place and what is open", () => {
  assert.match(A.asstSuggestions("map", { marked: { type: "point" } })[0], /Buffer the point I marked/);
  assert.match(A.asstSuggestions("map", {})[0], /Mark a point/);
  assert.match(A.asstSuggestions("chat", { item: "x" })[0], /Summarize/);
  assert.equal(A.asstSuggestions("chat", {}).length, 4);
});

test("a turn's new tool answers are the ones after the conversation it started from", () => {
  const before = [{ role: "user", text: "buffer" }];
  const after = [
    ...before,
    { role: "assistant", calls: [{ id: "r", name: "run_gp_task", input: { task: "CreateBuffers" } }] },
    { role: "tool", results: [{ id: "r", text: "{\"bufferLayer\":{\"url\":\"u\"}}", isError: false }] },
  ];
  assert.deepEqual(A.asstNewResults(before, after), [{ call: after[1].calls[0], text: "{\"bufferLayer\":{\"url\":\"u\"}}" }]);
  assert.deepEqual(A.asstNewResults(after, after), []);
  assert.match(A.asstChangeSummary({ name: "run_gp_task", input: { service: "System/SpatialAnalysisTools", task: "CreateBuffers" } }),
    /^Create Buffers from System\/SpatialAnalysisTools\. Its result is saved as a new layer of yours\.$/);
});

test("a connection needs a name, and a key unless it is a compatible server or keeps the one it has", () => {
  assert.equal(S.asstSetCheckConnection({ name: "", provider: "anthropic", key: "k" }, null).field, "name");
  assert.equal(S.asstSetCheckConnection({ name: "Claude", provider: "anthropic" }, null).field, "key");
  const held = { id: "c1", name: "Claude", provider: "anthropic", keySet: true, keyEnds: "abcd" };
  assert.deepEqual(S.asstSetCheckConnection({ name: "Claude 2", provider: "anthropic" }, held).connection,
    { id: "c1", name: "Claude 2", provider: "anthropic", endpoint: null, keySet: true, keyEnds: "abcd", newKey: null });
  // A kept Anthropic key is not OpenAI's.
  assert.equal(S.asstSetCheckConnection({ name: "Claude", provider: "openai" }, held).field, "key");
  assert.equal(S.asstSetCheckConnection({ name: "Local", provider: "compatible", endpoint: "localhost" }, null).field, "endpoint");
  assert.deepEqual(S.asstSetCheckConnection({ name: "Local", provider: "compatible", endpoint: "http://localhost:11434/v1/" }, null).connection,
    { id: null, name: "Local", provider: "compatible", endpoint: "http://localhost:11434/v1", keySet: false, keyEnds: null, newKey: null });
});

test("Save sends every connection, new keys only, and each place's choice; a place without a model it needs is named", () => {
  const draft = {
    connections: [
      { id: "a", name: "Claude", provider: "anthropic", keySet: true, newKey: null },
      { id: "b", name: "GPT", provider: "openai", newKey: "sk-new" },
      { id: "c", name: "Ollama", provider: "compatible", endpoint: "http://localhost:11434/v1", newKey: null },
    ],
    uses: { chat: { connection: "a", model: "" }, arcade: { connection: "b", model: "gpt-5-mini" }, form: { connection: "c", model: "llama3.3" }, map: null },
    admin: true,
  };
  const defaults = { anthropic: "claude-opus-5-5", openai: null, compatible: null };
  assert.deepEqual(S.asstSetCheck(draft, defaults).body, {
    connections: [
      { id: "a", name: "Claude", provider: "anthropic" },
      { id: "b", name: "GPT", provider: "openai", key: "sk-new" },
      { id: "c", name: "Ollama", provider: "compatible", endpoint: "http://localhost:11434/v1" },
    ],
    uses: { chat: { connection: "a", model: null }, arcade: { connection: "b", model: "gpt-5-mini" }, form: { connection: "c", model: "llama3.3" } },
    admin: true,
  });
  const noModel = { ...draft, uses: { filter: { connection: "b", model: "" } } };
  assert.equal(S.asstSetCheck(noModel, defaults).place, "filter");
  assert.equal(S.asstSetCheck({ ...draft, uses: { chat: { connection: "gone" } } }, defaults).place, "chat");
});

test("the card says a subscription is not a key, where the data goes, and where the assistant is on", () => {
  assert.match(S.asstSetKeyWords(null, "openai"), /subscription is not an API key/);
  assert.match(S.asstSetKeyWords({ provider: "anthropic", keySet: true, keyEnds: "abcd" }, "anthropic"), /ending in abcd/);
  assert.match(S.asstSetKeyWords(null, "compatible"), /Ollama asks for none/);
  assert.match(S.asstSetOutWords("anthropic"), /sent to Anthropic \(Claude\), under your organization's account/);
  assert.match(S.asstSetOutWords("compatible", "http://gpu.local:11434/v1"), /sent to the server at gpu\.local:11434/);
  assert.equal(S.asstSetStateWords({ connections: [], uses: {} }), "Off. Members do not see an assistant anywhere.");
  assert.equal(S.asstSetStateWords({
    places: ["chat", "arcade"], connections: [{ id: "a", name: "Claude" }],
    uses: { chat: { connection: "a", modelInUse: "claude-opus-5-5", on: true }, arcade: { connection: "a", on: false } },
  }), "On in 1 place: Studio conversation (Claude, claude-opus-5-5).");
  assert.match(S.asstSetConnectionLine({ provider: "compatible", endpoint: "http://gpu.local:11434/v1" }), /at gpu\.local:11434$/);
  assert.notEqual(S.asstSetNewId(["c0"], () => 0), "c0");
});

test("Undo is offered for what can be put back, once, and the next message says what was undone", () => {
  const made = { kind: "used", name: "create_web_map", id: "m", result: "{\"id\":\"x\"}" };
  assert.equal(A.asstUndoable(made, []), true);
  assert.equal(A.asstUndoable(made, ["m"]), false);
  assert.equal(A.asstUndoable({ ...made, kind: "failed" }, []), false);
  assert.equal(A.asstUndoable({ kind: "used", name: "apply_edits", id: "e" }, []), false);
  assert.equal(A.asstUndoable({ kind: "used", name: "run_gp_task", id: "r", result: "{\"jobStatus\":\"esriJobSubmitted\"}" }, []), false);
  assert.equal(A.asstUndoable({ kind: "used", name: "gp_job_status", id: "g", result: "{\"v\":\"{\\\"itemId\\\":\\\"abc\\\"}\"}" }, []), true);
  assert.equal(A.asstWithNotes("go on", []), "go on");
  assert.equal(A.asstWithNotes("go on", ["Made a web map"]), "(Since your last answer I undid: Made a web map.)\ngo on");
});

test("a query's answer is a table of its fields, without the shape's, at most eight columns and fifty rows", () => {
  const fields = [{ name: "OBJECTID", type: "esriFieldTypeOID" }, { name: "name", alias: "Name", type: "esriFieldTypeString" },
    { name: "built", type: "esriFieldTypeDate" }, { name: "Shape__Area", type: "esriFieldTypeDouble" }];
  const features = Array.from({ length: 60 }, (_, i) => ({ attributes: { OBJECTID: i + 1, name: `n${i}`, built: Date.UTC(2020, 0, 2), Shape__Area: 1.5 } }));
  const t = A.asstResultTable({ kind: "used", name: "query_features", result: JSON.stringify({ objectIdFieldName: "OBJECTID", fields, features }) });
  assert.deepEqual(t.columns.map(c => c.label), ["OBJECTID", "Name", "built"]);
  assert.equal(t.rows.length, 50);
  assert.deepEqual(t.rows[0], ["1", "n0", "2020-01-02"]);
  assert.equal(t.chart, null, "rows that are features are not charted");
  assert.equal(A.asstResultWords(t), "60 results, first 50 shown as a table");
});

test("statistics grouped by a field are charted, largest first, and the words say so", () => {
  const result = JSON.stringify({ fields: [{ name: "kind", type: "esriFieldTypeString" }, { name: "n", type: "esriFieldTypeInteger" }],
    features: [{ attributes: { kind: "oak", n: 3 } }, { attributes: { kind: null, n: 9 } }, { attributes: { kind: "pine", n: 5 } }] });
  const t = A.asstResultTable({ kind: "used", name: "query_features", result });
  assert.deepEqual(t.chart, { by: "kind", of: "n", bars: [{ label: "(none)", value: 9 }, { label: "pine", value: 5 }, { label: "oak", value: 3 }] });
  assert.equal(A.asstResultWords(t), "3 results as a table and a chart");
});

test("nothing is a table that is not a query's features: another tool, a failure, a count, an answer cut short", () => {
  const ok = JSON.stringify({ features: [{ attributes: { a: 1 } }] });
  assert.equal(A.asstResultTable({ kind: "used", name: "search_items", result: ok }), null);
  assert.equal(A.asstResultTable({ kind: "failed", name: "query_features", result: ok }), null);
  assert.equal(A.asstResultTable({ kind: "used", name: "query_features", result: "{\"count\":4}" }), null);
  assert.equal(A.asstResultTable({ kind: "used", name: "query_features", result: "{\"features\":[{\"attr" }), null);
  assert.deepEqual(A.asstResultTable({ kind: "used", name: "query_features", result: ok }).columns, [{ name: "a", label: "a", type: null }]);
});

test("an attached file is named for the import and told to the model, with what undoing said beside it", () => {
  assert.equal(A.asstAttachName("Ağaç Sayımı 2026.csv"), "agac_sayimi_2026");
  assert.equal(A.asstAttachName("2026.geojson"), "data_2026");
  assert.equal(A.asstAttachName("...csv"), "data");
  const said = A.asstAttachNote("trees.csv", { services: { feature: "https://h/rest/services/hosted/trees/FeatureServer/0" }, fields: [{ name: "kind" }, { name: "age" }] }, "private");
  assert.equal(said, "I attached trees.csv; it is published as the hosted layer hosted/trees (https://h/rest/services/hosted/trees/FeatureServer/0), private to me, with the fields kind, age.");
  assert.equal(A.asstWithNotes("buffer them", ["Made a web map", { said }]),
    `(Since your last answer I undid: Made a web map.)\n(${said})\nbuffer them`);
});
