// Studio › an image service's page › "Save as new layer" (ADR-325 §5.10): one raster function over this image service,
// run by the Raster Analysis Service's GenerateRaster and written as a new hosted image service in the member's content.
// The request and the sentences are plain functions so they can be tested in Node (tests/studio-js/raster-save.test.js).
"use strict";

/** The functions offered, each with the arguments its form asks for. Names are the raster function's own. */
const rsvFunctions = [
  { id: "Slope", label: "Slope (degrees)", fields: [] },
  { id: "Aspect", label: "Aspect (compass degrees)", fields: [] },
  {
    id: "Hillshade", label: "Hillshade",
    fields: [
      { id: "Azimuth", label: "Sun azimuth, degrees", value: "315" },
      { id: "Altitude", label: "Sun altitude, degrees", value: "45" },
      { id: "ZFactor", label: "Z factor", value: "1" },
    ],
  },
  {
    id: "Remap", label: "Remap ranges to classes",
    fields: [{ id: "Ranges", label: "Ranges, one per line: low high class", value: "0 30 1\n30 90 2", multiline: true }],
  },
  {
    id: "RasterCalculator", label: "Calculate (map algebra)",
    fields: [{ id: "Expression", label: "Expression over r, this raster's first band", value: "r * 2" }],
  },
];

/** The rules an output name meets on the server (ADR-325 §5.2), said before the job is sent. */
function rsvNameProblem(name) {
  const n = String(name || "").trim();
  if (!n) return "Give the new layer a name.";
  if (!/^[A-Za-z0-9][A-Za-z0-9_ -]{0,39}$/.test(n)) {
    return "A name is letters, digits, spaces, '_' and '-', at most 40, starting with a letter or digit.";
  }
  return null;
}

/** Remap's text, one "low high class" per line, as InputRanges and OutputValues; or the line that is wrong. */
function rsvRanges(text) {
  const ranges = [];
  const values = [];
  const lines = String(text || "").split(/\r?\n/).map(l => l.trim()).filter(Boolean);
  for (const [i, line] of lines.entries()) {
    const parts = line.split(/[\s,;]+/).map(Number);
    if (parts.length !== 3 || parts.some(p => !Number.isFinite(p)) || parts[0] >= parts[1]) {
      return { error: `Line ${i + 1} is not "low high class" with low below high: ${line}` };
    }
    ranges.push(parts[0], parts[1]);
    values.push(parts[2]);
  }
  if (values.length === 0) return { error: "Give at least one range: low high class." };
  return { ranges, values };
}

/**
 * The submitJob form for one function over an image service, or why it cannot be sent.
 * @param {string} fn one of rsvFunctions' ids
 * @param {Record<string,string>} args the form's values by field id
 * @param {string} serviceUrl the image service's absolute URL
 * @param {string} name the new layer's name
 * @returns {{form?: Record<string,string>, error?: string}}
 */
function rsvRequest(fn, args, serviceUrl, name) {
  const problem = rsvNameProblem(name);
  if (problem) return { error: problem };
  const outputName = JSON.stringify({ serviceProperties: { name: String(name).trim() } });
  const input = { url: serviceUrl };
  let rasterFunction;

  switch (fn) {
    case "Slope":
    case "Aspect":
      rasterFunction = { rasterFunction: fn, rasterFunctionArguments: { Raster: input } };
      break;
    case "Hillshade": {
      const numbers = {};
      for (const key of ["Azimuth", "Altitude", "ZFactor"]) {
        const v = Number(String(args?.[key] ?? "").trim());
        if (String(args?.[key] ?? "").trim() === "" || !Number.isFinite(v)) return { error: `${key} is a number.` };
        numbers[key] = v;
      }
      rasterFunction = { rasterFunction: "Hillshade", rasterFunctionArguments: { ...numbers, Raster: input } };
      break;
    }
    case "Remap": {
      const read = rsvRanges(args?.Ranges);
      if (read.error) return { error: read.error };
      rasterFunction = {
        rasterFunction: "Remap",
        rasterFunctionArguments: { InputRanges: read.ranges, OutputValues: read.values, Raster: input },
      };
      break;
    }
    case "RasterCalculator": {
      const expression = String(args?.Expression || "").trim();
      if (!expression) return { error: "Write an expression, such as r * 2." };
      rasterFunction = {
        rasterFunction: "RasterCalculator",
        rasterFunctionArguments: { InputNames: ["r"], Expression: expression, Rasters: [input] },
      };
      break;
    }
    default:
      return { error: `${fn} is not offered here.` };
  }

  return { form: { rasterFunction: JSON.stringify(rasterFunction), outputName, f: "json" } };
}

/** What the status line says for a job document, and whether it is finished. */
function rsvJobSaid(job) {
  const status = job?.jobStatus || "";
  const last = (job?.messages || []).map(m => m.description).filter(Boolean).pop();
  switch (status) {
    case "esriJobSubmitted":
    case "esriJobWaiting":
      return { done: false, text: "Waiting for its turn: one raster job runs at a time on this server." };
    case "esriJobExecuting":
      return { done: false, text: last ? `Running: ${last}` : "Running…" };
    case "esriJobSucceeded":
      return { done: true, ok: true, text: "Saved as a new layer." };
    case "esriJobCancelled":
    case "esriJobCancelling":
      return { done: status === "esriJobCancelled", text: "Cancelled." };
    case "esriJobFailed":
      return { done: true, text: `It failed: ${last || "the server gave no reason."}` };
    default:
      return { done: false, text: "Sent…" };
  }
}

const rsvService = "/rest/services/System/RasterAnalysisTools/GPServer/GenerateRaster";

/** The job in flight or last finished, by the image service it was started from; it outlives a redraw of the page. */
const rsvJobs = new Map();

function rsvFieldsHtml(fn) {
  const spec = rsvFunctions.find(f => f.id === fn) || rsvFunctions[0];
  return spec.fields.map(f => `
      <label for="rsvArg-${h(f.id)}">${h(f.label)}</label>
      ${f.multiline
        ? `<textarea id="rsvArg-${h(f.id)}" data-rsv-arg="${h(f.id)}" rows="3">${h(f.value)}</textarea>`
        : `<input id="rsvArg-${h(f.id)}" data-rsv-arg="${h(f.id)}" value="${h(f.value)}" inputmode="decimal">`}`).join("");
}

/** The panel, drawn into the host the service page gives it. Called again whenever that page is redrawn. */
function rasterSaveDraw(host, item) {
  if (!host || !item || typeof document === "undefined") return;
  const focused = host.contains(document.activeElement) ? document.activeElement.id : null;
  const job = rsvJobs.get(item.name);
  const base = String(item.name).split("/").pop();

  host.innerHTML = `
    <details class="rsv" id="rsvPanel"${job ? " open" : ""}>
      <summary>Save as new layer</summary>
      <p class="hint">Runs a raster function over this image service and writes the result as a new imagery layer
        in your content. It runs on the server; you can leave this page.</p>
      <form id="rsvForm" novalidate>
        <label for="rsvFunction">Function</label>
        <select id="rsvFunction">${rsvFunctions.map(f => `<option value="${h(f.id)}">${h(f.label)}</option>`).join("")}</select>
        <div id="rsvArgs">${rsvFieldsHtml(rsvFunctions[0].id)}</div>
        <label for="rsvName">New layer name</label>
        <input id="rsvName" value="${h(`${base}_result`)}" maxlength="40" autocomplete="off">
        <p><button type="submit" class="btn" id="rsvRun"${job && !job.done ? ' aria-disabled="true"' : ""}>Save as new layer</button></p>
      </form>
      <p class="hint" id="rsvSays" role="status" aria-live="polite">${job ? h(job.text) : ""}${
        job?.itemId ? ` <a href="#/item/${encodeURIComponent(job.itemId)}" id="rsvOpen">Open the new layer</a>` : ""}</p>
    </details>`;

  if (focused && document.getElementById(focused)) document.getElementById(focused).focus();

  const pick = document.getElementById("rsvFunction");
  pick.addEventListener("change", () => {
    document.getElementById("rsvArgs").innerHTML = rsvFieldsHtml(pick.value);
  });

  document.getElementById("rsvForm").addEventListener("submit", async event => {
    event.preventDefault();
    const says = document.getElementById("rsvSays");
    const args = {};
    for (const el of host.querySelectorAll("[data-rsv-arg]")) args[el.dataset.rsvArg] = el.value;
    const serviceUrl = `${location.origin}/rest/services/${item.name}/ImageServer`;
    const built = rsvRequest(pick.value, args, serviceUrl, document.getElementById("rsvName").value);
    if (built.error) {
      says.textContent = built.error;
      return;
    }

    // aria-disabled rather than disabled while it runs: a disabled button drops the focus it holds to the page.
    const run = document.getElementById("rsvRun");
    if (run.getAttribute("aria-disabled") === "true") {
      says.textContent = "It is still running; this page says when it has finished.";
      return;
    }
    run.setAttribute("aria-disabled", "true");
    says.textContent = "Sending…";
    try {
      const sent = await api(`${rsvService}/submitJob`, { method: "POST", body: new URLSearchParams(built.form) });
      if (sent?.error) throw new Error(sent.error.message);
      rsvFollow(host, item, sent.jobId);
    } catch (e) {
      says.textContent = `Not sent: ${e.message}`;
      run.removeAttribute("aria-disabled");
    }
  });
}

/** Asks for the job every two seconds until it finishes, keeping what it says on the page that started it. */
async function rsvFollow(host, item, jobId) {
  const state = { jobId, done: false, text: "Sent…" };
  rsvJobs.set(item.name, state);

  while (!state.done) {
    await new Promise(r => setTimeout(r, 2000));
    try {
      const said = rsvJobSaid(await api(`${rsvService}/jobs/${encodeURIComponent(jobId)}?f=json`));
      Object.assign(state, said);
      if (said.ok) {
        const result = await api(`${rsvService}/jobs/${encodeURIComponent(jobId)}/results/outRaster?f=json`);
        state.itemId = result?.value?.itemId || null;
      }
    } catch (e) {
      Object.assign(state, { done: true, text: `Its status could not be read: ${e.message}` });
    }

    // Only the status line and the button change, so focus stays where the reader left it.
    const says = host.isConnected ? host.querySelector("#rsvSays") : null;
    if (says) {
      says.innerHTML = `${h(state.text)}${state.itemId
        ? ` <a href="#/item/${encodeURIComponent(state.itemId)}" id="rsvOpen">Open the new layer</a>` : ""}`;
      const run = host.querySelector("#rsvRun");
      if (run && state.done) run.removeAttribute("aria-disabled");
    }
  }
}

if (typeof module !== "undefined") {
  module.exports = { rsvFunctions, rsvNameProblem, rsvRanges, rsvRequest, rsvJobSaid };
}
