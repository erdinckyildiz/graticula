// Studio › an image service's page › Save as new layer (ADR-325 §5.10): the GenerateRaster request each function
// builds, and what the aria-live status says for each job state.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

globalThis.h = value => String(value ?? "").replace(/[&<>"']/g,
  c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

const R = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "raster-save.js"));
const url = "https://example.test/rest/services/hosted/dem/ImageServer";

test("a slope is the function over the service's URL, and the output is a new service's name", () => {
  const { form } = R.rsvRequest("Slope", {}, url, " dem_slope ");
  assert.deepEqual(JSON.parse(form.rasterFunction), { rasterFunction: "Slope", rasterFunctionArguments: { Raster: { url } } });
  assert.deepEqual(JSON.parse(form.outputName), { serviceProperties: { name: "dem_slope" } });
  assert.equal(form.f, "json");
  assert.equal(form.functionArguments, undefined);
});

test("a hillshade sends its sun and z factor as numbers, and refuses a word", () => {
  const { form } = R.rsvRequest("Hillshade", { Azimuth: "270", Altitude: "30", ZFactor: "2.5" }, url, "hs");
  assert.deepEqual(JSON.parse(form.rasterFunction).rasterFunctionArguments, { Azimuth: 270, Altitude: 30, ZFactor: 2.5, Raster: { url } });
  assert.deepEqual(R.rsvRequest("Hillshade", { Azimuth: "west", Altitude: "30", ZFactor: "1" }, url, "hs"),
    { error: "Sun azimuth (degrees) must be a number, such as 315.", field: "Azimuth" });
  assert.equal(R.rsvRequest("Hillshade", { Azimuth: "315", Altitude: "120", ZFactor: "1" }, url, "hs").error,
    "Sun altitude (degrees) is from 0 to 90.");
});

test("remap's lines become InputRanges and OutputValues, and a bad line is named", () => {
  const { form } = R.rsvRequest("Remap", { Ranges: "0 30 1\n30, 90, 2\n" }, url, "cls");
  const a = JSON.parse(form.rasterFunction).rasterFunctionArguments;
  assert.deepEqual(a.InputRanges, [0, 30, 30, 90]);
  assert.deepEqual(a.OutputValues, [1, 2]);
  assert.match(R.rsvRequest("Remap", { Ranges: "0 30 1\n90 30 2" }, url, "cls").error, /^Line 2 /);
  assert.match(R.rsvRequest("Remap", { Ranges: "" }, url, "cls").error, /at least one range/);
  assert.equal(R.rsvRequest("Remap", { Ranges: "0 30 1\n20 90 2" }, url, "cls").error,
    "Line 2 overlaps line 1: a value would be in two classes.");
  assert.equal(R.rsvRequest("Remap", { Ranges: "0 30 1\n20 90 2" }, url, "cls").field, "Ranges");
});

test("a calculation names this raster r", () => {
  const { form } = R.rsvRequest("RasterCalculator", { Expression: "r * 2 - 100" }, url, "alg");
  assert.deepEqual(JSON.parse(form.rasterFunction), {
    rasterFunction: "RasterCalculator",
    rasterFunctionArguments: { InputNames: ["r"], Expression: "r * 2 - 100", Rasters: [{ url }] },
  });
});

test("a name the server would refuse is said before anything is sent", () => {
  assert.deepEqual(R.rsvRequest("Slope", {}, url, ""), { error: "Give the new layer a name.", field: "name" });
  assert.match(R.rsvRequest("Slope", {}, url, "_x").error, /starting with a letter or digit/);
  assert.match(R.rsvRequest("Slope", {}, url, "a".repeat(41)).error, /at most 40/);
  assert.equal(R.rsvNameProblem("Slope of dem"), null);
});

test("each job state says where it is, and only an end is done", () => {
  assert.deepEqual(R.rsvJobSaid({ jobStatus: "esriJobSubmitted" }).done, false);
  const running = R.rsvJobSaid({ jobStatus: "esriJobExecuting", messages: [{ description: "Computed 40%." }] });
  assert.equal(running.text, "Running…", "the live line says the stage only");
  assert.equal(running.detail, "Computed 40%.");
  assert.deepEqual(R.rsvJobSaid({ jobStatus: "esriJobSucceeded" }, "dem_slope"), { done: true, ok: true, text: "Saved as dem_slope." });
  const failed = R.rsvJobSaid({ jobStatus: "esriJobFailed", messages: [{ description: "Started." }, { description: "Out of quota." }] });
  assert.equal(failed.done, true);
  assert.equal(failed.text, "Not saved: Out of quota.");
  assert.equal(R.rsvJobSaid({ jobStatus: "esriJobCancelled" }).done, true);
});

test("every offered function builds a request with its default arguments", () => {
  for (const f of R.rsvFunctions) {
    const args = Object.fromEntries(f.fields.map(x => [x.id, x.value]));
    assert.ok(R.rsvRequest(f.id, args, url, "x").form, f.id);
  }
});

test("only the hillshade's numbers get a decimal keypad; an expression takes letters", () => {
  assert.match(R.rsvFieldsHtml("Hillshade"), /inputmode="decimal"/);
  const expression = R.rsvFieldsHtml("RasterCalculator");
  assert.doesNotMatch(expression, /inputmode/);
  assert.match(expression, /autocapitalize="off"/);
  assert.match(R.rsvFieldsHtml("Remap"), /aria-describedby="rsvArg-Ranges-hint rsvArg-Ranges-error"/);
});

test("a redraw keeps what the reader had typed", () => {
  assert.match(R.rsvFieldsHtml("RasterCalculator", { Expression: "(r - 100) / 2" }), /value="\(r - 100\) \/ 2"/);
});

test("a refusal says the server's sentence, and an unreachable server says to try again", () => {
  assert.equal(R.rsvFailureSaid(Object.assign(new Error("An image service named 'x' already exists."), { status: 400 })),
    "Not sent: An image service named 'x' already exists.");
  assert.equal(R.rsvFailureSaid(new TypeError("Failed to fetch")), "Could not reach the server. Try again.");
});

test("a finished job links its item, or My content when the item is not known", () => {
  assert.match(R.rsvStatusHtml({ text: "Saved as x.", ok: true, itemId: "abc" }), /href="#\/item\/abc"/);
  assert.match(R.rsvStatusHtml({ text: "Saved as x.", ok: true, itemId: null }), /href="#\/content"/);
  assert.doesNotMatch(R.rsvStatusHtml({ text: "Not saved: no." }), /href/);
});

/** A stand-in for #rasterSaveHost: the status line and the button, as rsvPaint reads them. */
function fakePanel(item) {
  const says = { innerHTML: "", classes: new Set(), classList: { toggle(c, on) { if (on) says.classes.add(c); else says.classes.delete(c); } } };
  const attrs = {};
  const run = {
    setAttribute: (k, v) => { attrs[k] = v; }, removeAttribute: k => { delete attrs[k]; }, getAttribute: k => attrs[k] ?? null,
  };
  return { dataset: { item }, says, run, querySelector: s => (s === "#rsvSays" ? says : s === "#rsvRun" ? run : null) };
}

test("a page redrawn while a job runs shows its end on the new panel, not the detached one", async () => {
  const first = fakePanel("hosted/dem");
  const second = fakePanel("hosted/dem");
  let current = first;
  const answers = [{ jobStatus: "esriJobExecuting" }, { jobStatus: "esriJobSucceeded" }, { value: { itemId: "abc" } }];
  let polls = 0;
  const state = await R.rsvFollow("hosted/dem", "j1", "dem_slope", {
    api: async () => answers.shift(),
    // The page rebuilds its head card after the first poll, as drawServiceHead does when the reader comes back.
    wait: async () => { if (++polls === 2) current = second; },
    panel: () => current,
  });

  assert.equal(state.done, true);
  assert.equal(first.run.getAttribute("aria-disabled"), "true", "the old panel was left as it was when it went");
  assert.match(second.says.innerHTML, /^Saved as dem_slope\. <a href="#\/item\/abc"/);
  assert.equal(second.run.getAttribute("aria-disabled"), null);
  assert.equal(R.rsvJobs.get("hosted/dem"), state);
});

test("a panel for another image service is never painted", () => {
  const other = fakePanel("hosted/other");
  assert.equal(R.rsvPaint(other, "hosted/dem", { done: false, text: "Running…" }), false);
  assert.equal(other.says.innerHTML, "");
});

test("a failure is painted as one: its lead in bold and the error class", () => {
  const panel = fakePanel("hosted/dem");
  R.rsvPaint(panel, "hosted/dem", R.rsvJobSaid({ jobStatus: "esriJobFailed", messages: [{ description: "Out of quota." }] }));
  assert.equal(panel.says.innerHTML, "<b>Not saved:</b> Out of quota.");
  assert.ok(panel.says.classes.has("rsv-bad"));
  R.rsvPaint(panel, "hosted/dem", { done: false, text: "Running…" });
  assert.ok(!panel.says.classes.has("rsv-bad"));
});

test("the server's refusal of an expression is said in Studio's words and points at the field", () => {
  const rest = "RasterCalculator's Expression uses 'foo', which is none of its InputNames (r). Name each input once.";
  assert.equal(R.rsvRefusalText(rest), "The expression uses 'foo'. Use r, numbers, + - * / and parentheses.");
  assert.equal(R.rsvFieldOf(rest, "RasterCalculator"), "Expression");
  assert.equal(R.rsvFieldOf("Remap's `InputRanges` are a low and a high for each of its `OutputValues`.", "Remap"), "Ranges");
  assert.equal(R.rsvFieldOf("An image service named 'x' already exists.", "Slope"), null);
  assert.equal(R.rsvFailureSaid(Object.assign(new Error(rest), { status: 400 })),
    "Not sent: The expression uses 'foo'. Use r, numbers, + - * / and parentheses.");
});

test("a step within a stage changes the progress line and leaves the live line as it was", () => {
  const panel = fakePanel("hosted/dem");
  const progress = { textContent: "" };
  const find = panel.querySelector;
  panel.querySelector = sel => (sel === "#rsvProgress" ? progress : find(sel));
  R.rsvPaint(panel, "hosted/dem", R.rsvJobSaid({ jobStatus: "esriJobExecuting", messages: [{ description: "Computed 20%." }] }));
  const said = panel.says.innerHTML;
  R.rsvPaint(panel, "hosted/dem", R.rsvJobSaid({ jobStatus: "esriJobExecuting", messages: [{ description: "Computed 40%." }] }));
  assert.equal(panel.says.innerHTML, said);
  assert.equal(said, "Running…");
  assert.equal(progress.textContent, "Computed 40%.");
  R.rsvPaint(panel, "hosted/dem", R.rsvJobSaid({ jobStatus: "esriJobSucceeded" }, "x"));
  assert.equal(progress.textContent, "");
});
