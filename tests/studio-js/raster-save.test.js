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
  assert.equal(R.rsvRequest("Hillshade", { Azimuth: "west", Altitude: "30", ZFactor: "1" }, url, "hs").error, "Azimuth is a number.");
});

test("remap's lines become InputRanges and OutputValues, and a bad line is named", () => {
  const { form } = R.rsvRequest("Remap", { Ranges: "0 30 1\n30, 90, 2\n" }, url, "cls");
  const a = JSON.parse(form.rasterFunction).rasterFunctionArguments;
  assert.deepEqual(a.InputRanges, [0, 30, 30, 90]);
  assert.deepEqual(a.OutputValues, [1, 2]);
  assert.match(R.rsvRequest("Remap", { Ranges: "0 30 1\n90 30 2" }, url, "cls").error, /^Line 2 /);
  assert.match(R.rsvRequest("Remap", { Ranges: "" }, url, "cls").error, /at least one range/);
});

test("a calculation names this raster r", () => {
  const { form } = R.rsvRequest("RasterCalculator", { Expression: "r * 2 - 100" }, url, "alg");
  assert.deepEqual(JSON.parse(form.rasterFunction), {
    rasterFunction: "RasterCalculator",
    rasterFunctionArguments: { InputNames: ["r"], Expression: "r * 2 - 100", Rasters: [{ url }] },
  });
});

test("a name the server would refuse is said before anything is sent", () => {
  assert.equal(R.rsvRequest("Slope", {}, url, "").error, "Give the new layer a name.");
  assert.match(R.rsvRequest("Slope", {}, url, "_x").error, /starting with a letter or digit/);
  assert.match(R.rsvRequest("Slope", {}, url, "a".repeat(41)).error, /at most 40/);
  assert.equal(R.rsvNameProblem("Slope of dem"), null);
});

test("each job state says where it is, and only an end is done", () => {
  assert.deepEqual(R.rsvJobSaid({ jobStatus: "esriJobSubmitted" }).done, false);
  assert.equal(R.rsvJobSaid({ jobStatus: "esriJobExecuting", messages: [{ description: "Computed 40%." }] }).text, "Running: Computed 40%.");
  assert.deepEqual(R.rsvJobSaid({ jobStatus: "esriJobSucceeded" }), { done: true, ok: true, text: "Saved as a new layer." });
  const failed = R.rsvJobSaid({ jobStatus: "esriJobFailed", messages: [{ description: "Started." }, { description: "Out of quota." }] });
  assert.equal(failed.done, true);
  assert.equal(failed.text, "It failed: Out of quota.");
  assert.equal(R.rsvJobSaid({ jobStatus: "esriJobCancelled" }).done, true);
});

test("every offered function builds a request with its default arguments", () => {
  for (const f of R.rsvFunctions) {
    const args = Object.fromEntries(f.fields.map(x => [x.id, x.value]));
    assert.ok(R.rsvRequest(f.id, args, url, "x").form, f.id);
  }
});
