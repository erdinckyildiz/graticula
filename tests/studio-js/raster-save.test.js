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
  assert.equal(R.rsvFailureSaid(Object.assign(new Error("The service x said no."), { status: 400 })),
    "Not sent: The service x said no.");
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
  assert.equal(R.rsvFieldOf("The service said no.", "Slope"), null);
  assert.equal(R.rsvFailureSaid(Object.assign(new Error(rest), { status: 400 })),
    "Not sent: The expression uses 'foo'. Use r, numbers, + - * / and parentheses.");
});

test("a step within a stage changes the progress line and leaves the live line as it was", () => {
  const panel = fakePanel("hosted/dem");
  const progress = { textContent: "" };
  const find = panel.querySelector;
  panel.querySelector = sel => (sel === "#rsvProgress" ? progress : find(sel));
  const at = (job, extra) => ({ jobId: "j1", since: Date.now(), ...R.rsvJobSaid(job), ...extra });
  R.rsvPaint(panel, "hosted/dem", at({ jobStatus: "esriJobExecuting", progress: { type: "step", percent: 20 } }));
  const said = panel.says.innerHTML;
  R.rsvPaint(panel, "hosted/dem", at({ jobStatus: "esriJobExecuting", progress: { type: "step", percent: 40 } }));
  assert.equal(panel.says.innerHTML, said);
  assert.equal(said, "Running…");
  assert.match(progress.textContent, /^40%, 0:0\d$/);
  R.rsvPaint(panel, "hosted/dem", R.rsvJobSaid({ jobStatus: "esriJobSucceeded" }, "x"));
  assert.equal(progress.textContent, "");
});

// ------------------------------------------------------------------ the design review of 2026-12-09 (R1–R9)

test("R1: the documented step progressor gives the percent; a default one gives none", () => {
  assert.equal(R.rsvJobSaid({ jobStatus: "esriJobExecuting", progress: { type: "step", message: "25% done", percent: 25 } }).percent, 25);
  assert.equal(R.rsvJobSaid({ jobStatus: "esriJobExecuting", progress: { type: "default", message: "Executing..." } }).percent, null);
  const since = Date.UTC(2026, 11, 9, 10, 0, 0);
  assert.equal(R.rsvMeterText({ jobId: "j", done: false, percent: 25, since }, since + 14000), "25%, 0:14");
  assert.equal(R.rsvMeterText({ jobId: "j", done: false, percent: null, since }, since + 75000), "1:15", "the time alone, beside an indeterminate bar");
  assert.equal(R.rsvMeterText({ done: true }), "");
  assert.equal(R.rsvClock(3725), "1:02:05");
});

test("R2: a found job's form is read back from its inputs, and the line names the run", () => {
  const sent = JSON.stringify({ rasterFunction: "Hillshade", rasterFunctionArguments: { Azimuth: 270, Altitude: 30, ZFactor: 2, Raster: { url } } });
  assert.deepEqual(R.rsvFormOf(sent), { fn: "Hillshade", args: { Azimuth: "270", Altitude: "30", ZFactor: "2" } });
  const remap = JSON.stringify({ rasterFunction: "Remap", rasterFunctionArguments: { InputRanges: [0, 30, 30, 90], OutputValues: [1, 2], Raster: { url } } });
  assert.deepEqual(R.rsvFormOf(remap), { fn: "Remap", args: { Ranges: "0 30 1\n30 90 2" } });
  assert.deepEqual(R.rsvFormOf("Slope", JSON.stringify({ Raster: { url } })), { fn: "Slope", args: {} }, "a REST client's plain function name");
  assert.equal(R.rsvFormOf("Curvature"), null);
  assert.equal(R.rsvShort("Slope"), "Slope");
  assert.equal(R.rsvShort("RasterCalculator"), "Calculate");
});

test("R2: after a reload the found run fills the form and says so without an ellipsis", async () => {
  const name = "hosted/formback";
  const answers = {
    "/admin/jobs?running=true&mine=true": { jobs: [
      { id: "cccccccc-cccc-cccc-cccc-cccccccccccc", kind: "analysis.run", subject: "GenerateRaster", status: "running", started: "2026-12-09T10:00:00Z" },
    ] },
    [`${R.rsvService}/jobs/jcccccccccccccccccccccccccccccccc/inputs/rasterFunction?f=json`]: {
      value: JSON.stringify({ rasterFunction: "RasterCalculator", rasterFunctionArguments: { InputNames: ["r"], Expression: "r * 3", Rasters: [{ url: `https://x/rest/services/${name}/ImageServer` }] } }),
    },
    [`${R.rsvService}/jobs/jcccccccccccccccccccccccccccccccc/inputs/outputName?f=json`]: { value: JSON.stringify({ serviceProperties: { name: "dem_x3" } }) },
  };
  let deps = null;
  await R.rsvResume(name, { api: async u => answers[u], follow: (n, id, out, d) => { deps = d; } });
  assert.deepEqual(R.rsvForms.get(name), { open: true, fn: "RasterCalculator", args: { Expression: "r * 3" }, name: "dem_x3" });
  assert.equal(deps.text, "Found your Calculate run, writing dem_x3. It is still running.");
  assert.equal(deps.since, Date.UTC(2026, 11, 9, 10, 0, 0));
});

test("R2: a found run's sentence stays while it runs, and its end replaces it", async () => {
  const answers = [{ jobStatus: "esriJobExecuting" }, { jobStatus: "esriJobCancelled" }];
  const panel = fakePanel("hosted/kept");
  const seen = [];
  await R.rsvFollow("hosted/kept", "jk", "out", {
    api: async () => answers.shift(), wait: async () => {}, panel: () => panel, text: "Found your Slope run, writing out. It is still running.",
  });
  seen.push(panel.says.innerHTML);
  assert.deepEqual(seen, ["Cancelled. Nothing was saved."]);
});

test("R3: the link names the new layer", () => {
  assert.match(R.rsvStatusHtml({ text: "Saved as dem_slope.", ok: true, itemId: "abc", output: "dem_slope" }), />Open dem_slope<\/a>$/);
});

test("R4: a name that is taken is said in Studio's words and marks the name field", () => {
  const rest = "An image service named 'dem_slope' already exists.";
  assert.equal(R.rsvFieldOf(rest, "Slope"), "name");
  assert.equal(R.rsvRefusalText(rest), "A layer named dem_slope already exists. Choose another name.");
});

test("R5: after a save the name field offers the next free name", () => {
  assert.equal(R.rsvNextName("dem_slope"), "dem_slope_2");
  assert.equal(R.rsvNextName("dem_slope_2"), "dem_slope_3");
  R.rsvSaved(null, "hosted/saved", "dem_slope");
  assert.equal(R.rsvForms.get("hosted/saved").name, "dem_slope_2");
});

test("R6, R9: a pending cancel says Cancelling… on its button, and the name is read-only while a job runs", () => {
  const panel = fakePanelWithCancel("hosted/r6");
  const name = { readOnly: false };
  const find = panel.querySelector;
  panel.querySelector = sel => (sel === "#rsvName" ? name : find(sel));
  R.rsvPaint(panel, "hosted/r6", { jobId: "j", done: false, text: "Running…" });
  assert.equal(name.readOnly, true);
  assert.equal(panel.cancel.textContent, "Cancel run");
  R.rsvPaint(panel, "hosted/r6", { jobId: "j", done: false, cancelling: true, text: "Cancelling…" });
  assert.equal(panel.cancel.textContent, "Cancelling…");
  R.rsvPaint(panel, "hosted/r6", { jobId: "j", done: true, text: "Cancelled. Nothing was saved." });
  assert.equal(name.readOnly, false);
});

test("R7: cancelling says the server stops at its next checkpoint", () => {
  assert.equal(R.rsvJobSaid({ jobStatus: "esriJobCancelling" }).text,
    "Cancelling… The server stops at its next checkpoint, usually within a few seconds.");
});

test("R8: while the server is asked about a run, Run waits and nothing is cancellable", () => {
  const panel = fakePanelWithCancel("hosted/r8");
  R.rsvPaint(panel, "hosted/r8", { done: false, checking: true, text: "Checking for a run you already started…" });
  assert.equal(panel.run.getAttribute("aria-disabled"), "true");
  assert.equal(panel.cancel.hidden, true);
  assert.equal(panel.says.innerHTML, "Checking for a run you already started…");
});

// ------------------------------------------------------------------ D-524: Cancel, and a run found again after a reload

/** fakePanel with the Cancel button too. */
function fakePanelWithCancel(item) {
  const panel = fakePanel(item);
  const attrs = {};
  const cancel = {
    hidden: true,
    setAttribute: (k, v) => { attrs[k] = v; }, removeAttribute: k => { delete attrs[k]; }, getAttribute: k => attrs[k] ?? null,
  };
  const find = panel.querySelector;
  panel.cancel = cancel;
  panel.querySelector = s => (s === "#rsvCancel" ? cancel : find(s));
  return panel;
}

test("cancelling is not an end; cancelled is, and says nothing was saved", () => {
  const cancelling = R.rsvJobSaid({ jobStatus: "esriJobCancelling" });
  assert.equal(cancelling.done, false);
  assert.equal(cancelling.cancelling, true);
  assert.deepEqual(R.rsvJobSaid({ jobStatus: "esriJobCancelled" }), { done: true, text: "Cancelled. Nothing was saved." });
});

test("Cancel is offered only while a job the server knows is unfinished, and is busy once asked", () => {
  const panel = fakePanelWithCancel("hosted/dem");
  R.rsvPaint(panel, "hosted/dem", { done: false, text: "Sending…" });
  assert.equal(panel.cancel.hidden, true, "no job id yet: nothing to cancel");
  R.rsvPaint(panel, "hosted/dem", { jobId: "j1", done: false, text: "Running…" });
  assert.equal(panel.cancel.hidden, false);
  assert.equal(panel.cancel.getAttribute("aria-disabled"), null);
  R.rsvPaint(panel, "hosted/dem", { jobId: "j1", done: false, cancelling: true, text: "Cancelling…" });
  assert.equal(panel.cancel.getAttribute("aria-disabled"), "true");
  R.rsvPaint(panel, "hosted/dem", { jobId: "j1", done: true, text: "Cancelled. Nothing was saved." });
  assert.equal(panel.cancel.hidden, true);
});

test("Cancel posts ArcGIS's jobs/{id}/cancel and paints what it answered", async () => {
  const panel = fakePanelWithCancel("hosted/cancelme");
  R.rsvJobs.set("hosted/cancelme", { jobId: "jabc", done: false, text: "Running…" });
  const asked = [];
  const state = await R.rsvCancel("hosted/cancelme", {
    api: async (url, init) => { asked.push([url, init?.method, String(init?.body)]); return { jobId: "jabc", jobStatus: "esriJobCancelling" }; },
    panel: () => panel,
  });
  assert.deepEqual(asked, [["/rest/services/System/RasterAnalysisTools/GPServer/GenerateRaster/jobs/jabc/cancel", "POST", "f=json"]]);
  assert.equal(state.cancelling, true);
  assert.match(panel.says.innerHTML, /^Cancelling/);
  assert.equal(panel.cancel.getAttribute("aria-disabled"), "true");
  // Asked again while it is cancelling: nothing is sent.
  await R.rsvCancel("hosted/cancelme", { api: async () => { throw new Error("sent twice"); }, panel: () => panel });
});

test("a refused cancel says the server's sentence and leaves Cancel usable", async () => {
  const panel = fakePanelWithCancel("hosted/refused");
  R.rsvJobs.set("hosted/refused", { jobId: "jx", done: false, text: "Running…" });
  const state = await R.rsvCancel("hosted/refused", {
    api: async () => ({ error: { code: 400, message: "The job has finished." } }), panel: () => panel,
  });
  assert.equal(state.text, "Not cancelled: The job has finished.");
  assert.equal(panel.cancel.getAttribute("aria-disabled"), null);
});

test("the unfinished GenerateRaster jobs are picked from the job list, as GP job ids", () => {
  const listed = {
    jobs: [
      { id: "0f8fad5b-d9cb-469f-a165-70867728950e", kind: "analysis.run", subject: "GenerateRaster", status: "running" },
      { id: "11111111-1111-1111-1111-111111111111", kind: "analysis.run", subject: "CreateBuffers", status: "running" },
      { id: "22222222-2222-2222-2222-222222222222", kind: "analysis.run", subject: "GenerateRaster", status: "done" },
      { id: "33333333-3333-3333-3333-333333333333", kind: "tile.seed", subject: "GenerateRaster", status: "queued" },
    ],
  };
  assert.deepEqual(R.rsvUnfinished(listed), ["j0f8fad5bd9cb469fa16570867728950e"]);
  assert.deepEqual(R.rsvUnfinished(null), []);
});

test("a job reads an image service when any url in its function is that service's, whatever the origin", () => {
  const slope = JSON.stringify({ rasterFunction: "Slope", rasterFunctionArguments: { Raster: { url } } });
  assert.equal(R.rsvReads(slope, "hosted/dem"), true);
  assert.equal(R.rsvReads(slope, "hosted/de"), false);
  const calc = JSON.stringify({ rasterFunctionArguments: { Rasters: [{ url: "https://other.test/rest/services/Hosted/DEM/ImageServer/" }] } });
  assert.equal(R.rsvReads(calc, "hosted/dem"), true, "case and a trailing slash are the same service");
  assert.equal(R.rsvReads("not json", "hosted/dem"), false);
  assert.equal(R.rsvReads(undefined, "hosted/dem"), false);
});

test("after a reload the newest unfinished run over this service is followed, and the server is asked once", async () => {
  const name = "hosted/reloaded";
  const theirs = JSON.stringify({ rasterFunctionArguments: { Raster: { url: "https://x/rest/services/hosted/other/ImageServer" } } });
  const mine = JSON.stringify({ rasterFunctionArguments: { Raster: { url: `https://x/rest/services/${name}/ImageServer` } } });
  const answers = {
    "/admin/jobs?running=true&mine=true": { jobs: [
      { id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", kind: "analysis.run", subject: "GenerateRaster", status: "running" },
      { id: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", kind: "analysis.run", subject: "GenerateRaster", status: "queued" },
    ] },
    [`${R.rsvService}/jobs/jaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/inputs/rasterFunction?f=json`]: { value: theirs },
    [`${R.rsvService}/jobs/jbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb/inputs/rasterFunction?f=json`]: { value: mine },
    [`${R.rsvService}/jobs/jbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb/inputs/outputName?f=json`]: { value: JSON.stringify({ serviceProperties: { name: "dem_slope" } }) },
  };
  const asked = [];
  const followed = [];
  const deps = { api: async u => { asked.push(u); return answers[u]; }, follow: (...a) => followed.push(a.slice(0, 3)) };
  assert.equal(await R.rsvResume(name, deps), "jbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
  assert.deepEqual(followed, [[name, "jbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "dem_slope"]]);
  const count = asked.length;
  assert.equal(await R.rsvResume(name, deps), null, "a redraw does not ask again");
  assert.equal(asked.length, count);
});

test("no list, or no run over this service, leaves the form as it is", async () => {
  assert.equal(await R.rsvResume("hosted/quiet", { api: async () => { throw new Error("offline"); }, follow: () => assert.fail("followed") }), null);
  assert.equal(await R.rsvResume("hosted/none", { api: async () => ({ jobs: [] }), follow: () => assert.fail("followed") }), null);
});
