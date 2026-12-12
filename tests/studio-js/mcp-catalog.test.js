// New item › MCP catalog, ADR-344 §5.9 (o): which tools the form shows ticked and locked, and why.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const M = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "mcp-catalog-studio.js"));

M.setAnswer({
  enabled: true, always: ["describe_service", "get_item", "search_items"], withTasks: ["describe_gp_task", "gp_job_status"],
  tools: [],
});

test("the three every catalog includes are locked whatever is chosen", () => {
  assert.equal(M.mcIncluded("search_items", new Set()), "always");
  assert.equal(M.mcIncluded("get_item", new Set(["query_features"])), "always");
  assert.equal(M.mcIncluded("query_features", new Set(["query_features"])), "");
});

test("the task tools are locked only while a task is chosen", () => {
  assert.equal(M.mcIncluded("gp_job_status", new Set(["query_features"])), "");
  assert.equal(M.mcIncluded("gp_job_status", new Set(["run_gp_task"])), "task");
  // A toolbox's own tool is a task too.
  assert.equal(M.mcIncluded("describe_gp_task", new Set(["tb__go"])), "task");
});

test("a task is the task runner or a toolbox's tool", () => {
  assert.equal(M.mcIsTask("run_gp_task"), true);
  assert.equal(M.mcIsTask("tb__go"), true);
  assert.equal(M.mcIsTask("describe_gp_task"), false);
});

test("the item page counts the included tools a catalog does not name", () => {
  M.setAnswer({
    enabled: true, always: ["describe_service", "get_item", "search_items"], withTasks: ["describe_gp_task", "gp_job_status"],
    tools: ["describe_service", "get_item", "search_items", "describe_gp_task", "gp_job_status", "run_gp_task", "query_features"]
      .map(name => ({ name })),
  });
  assert.equal(M.mcAlwaysCount(["query_features"]), 3);
  assert.equal(M.mcAlwaysCount(["query_features", "search_items"]), 2);
  assert.equal(M.mcAlwaysCount(["run_gp_task"]), 5);
});

test("a first sentence does not end at an abbreviation", () => {
  assert.equal(M.mcFirstSentence("Search with the syntax, e.g. title:x. More."), "Search with the syntax, e.g. title:x.");
  assert.equal(M.mcFirstSentence("One. Two."), "One.");
});
