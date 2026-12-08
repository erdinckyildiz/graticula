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
  assert.equal(R.rsvJobSaid({ jobStatus: "esriJobExecuting", messages: [{ description: "Computed 40%." }] }).text, "Running: Computed 40%.");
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
