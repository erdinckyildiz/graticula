// Studio › an image service's page › "Save as new layer" (ADR-325 §5.10): one raster function over this image service,
// run by the Raster Analysis Service's GenerateRaster and written as a new hosted image service in the member's content.
// The request and the sentences are plain functions so they can be tested in Node (tests/studio-js/raster-save.test.js).
"use strict";

/**
 * The functions offered, each with the arguments its form asks for. Field ids are the raster function's own argument
 * names; `numeric` fields get a decimal keypad on a phone, and `min`/`max` bound what the function reads.
 */
const rsvFunctions = [
  { id: "Slope", label: "Slope (degrees)", fields: [] },
  { id: "Aspect", label: "Aspect (compass degrees)", fields: [] },
  {
    id: "Hillshade", label: "Hillshade",
    fields: [
      { id: "Azimuth", label: "Sun azimuth (degrees)", value: "315", numeric: true, min: 0, max: 360, example: "315" },
      { id: "Altitude", label: "Sun altitude (degrees)", value: "45", numeric: true, min: 0, max: 90, example: "45" },
      { id: "ZFactor", label: "Z factor", value: "1", numeric: true, example: "1" },
    ],
  },
  {
    id: "Remap", label: "Remap ranges to classes",
    fields: [{
      id: "Ranges", label: "Ranges", value: "0 30 1\n30 90 2", multiline: true,
      hint: "One per line: from, to, class. 0 30 1 makes values from 0 up to, but not including, 30 class 1. "
        + "Values outside every range have no value.",
    }],
  },
  {
    id: "RasterCalculator", label: "Calculate (map algebra)",
    fields: [{
      id: "Expression", label: "Expression", value: "r * 2", code: true,
      hint: "r is this layer's value. Numbers, + − × ÷ written as + - * /, and parentheses: (r - 100) / 2.",
    }],
  },
];

/** The rules an output name meets on the server (ADR-325 §5.2), said before the job is sent. */
function rsvNameProblem(name) {
  const n = String(name || "").trim();
  if (!n) return "Give the new layer a name.";
  if (!/^[A-Za-z0-9][A-Za-z0-9_ -]{0,39}$/.test(n)) {
    return "A name is letters, digits, spaces, '_' and '-', at most 40 characters, starting with a letter or digit.";
  }
  return null;
}

/** Remap's text, one "from to class" per line, as InputRanges and OutputValues; or the line that is wrong. */
function rsvRanges(text) {
  const ranges = [];
  const values = [];
  const lines = String(text || "").split(/\r?\n/).map(l => l.trim()).filter(Boolean);
  for (const [i, line] of lines.entries()) {
    const parts = line.split(/[\s,;]+/).map(Number);
    if (parts.length !== 3 || parts.some(p => !Number.isFinite(p)) || parts[0] >= parts[1]) {
      return { error: `Line ${i + 1} is not "from to class" with from below to: ${line}` };
    }
    // A range includes its from and not its to, so 0 30 and 30 90 meet without overlapping.
    for (let k = 0; k < ranges.length; k += 2) {
      if (parts[0] < ranges[k + 1] && ranges[k] < parts[1]) {
        return { error: `Line ${i + 1} overlaps line ${k / 2 + 1}: a value would be in two classes.` };
      }
    }
    ranges.push(parts[0], parts[1]);
    values.push(parts[2]);
  }
  if (values.length === 0) return { error: "Give at least one range: from, to, class." };
  return { ranges, values };
}

/**
 * The submitJob form for one function over an image service, or why it cannot be sent and which field is wrong.
 * @param {string} fn one of rsvFunctions' ids
 * @param {Record<string,string>} args the form's values by field id
 * @param {string} serviceUrl the image service's absolute URL
 * @param {string} name the new layer's name
 * @returns {{form?: Record<string,string>, error?: string, field?: string}}
 */
function rsvRequest(fn, args, serviceUrl, name) {
  const problem = rsvNameProblem(name);
  if (problem) return { error: problem, field: "name" };
  const outputName = JSON.stringify({ serviceProperties: { name: String(name).trim() } });
  const input = { url: serviceUrl };
  const spec = rsvFunctions.find(f => f.id === fn);
  let rasterFunction;

  switch (fn) {
    case "Slope":
    case "Aspect":
      rasterFunction = { rasterFunction: fn, rasterFunctionArguments: { Raster: input } };
      break;
    case "Hillshade": {
      const numbers = {};
      for (const f of spec.fields) {
        const text = String(args?.[f.id] ?? "").trim();
        const v = Number(text);
        if (text === "" || !Number.isFinite(v)) return { error: `${f.label} must be a number, such as ${f.example}.`, field: f.id };
        if ((f.min !== undefined && v < f.min) || (f.max !== undefined && v > f.max)) {
          return { error: `${f.label} is from ${f.min} to ${f.max}.`, field: f.id };
        }
        numbers[f.id] = v;
      }
      rasterFunction = { rasterFunction: "Hillshade", rasterFunctionArguments: { ...numbers, Raster: input } };
      break;
    }
    case "Remap": {
      const read = rsvRanges(args?.Ranges);
      if (read.error) return { error: read.error, field: "Ranges" };
      rasterFunction = {
        rasterFunction: "Remap",
        rasterFunctionArguments: { InputRanges: read.ranges, OutputValues: read.values, Raster: input },
      };
      break;
    }
    case "RasterCalculator": {
      const expression = String(args?.Expression || "").trim();
      if (!expression) return { error: "Write an expression, such as r * 2.", field: "Expression" };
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


/** What the status line says for a job document, whether it is finished, and whether it is a failure. */
function rsvJobSaid(job, name) {
  const status = job?.jobStatus || "";
  const last = (job?.messages || []).map(m => m.description).filter(Boolean).pop();
  switch (status) {
    case "esriJobSubmitted":
    case "esriJobWaiting":
      return { done: false, text: "Waiting for its turn: one raster job runs at a time on this server." };
    case "esriJobExecuting": {
      // The stage is announced; the step within it is shown beside the line, not in the live region (M4). The percent
      // is the documented step progressor's, when the server counts one (design review 2026-12-09, R1).
      const percent = job?.progress?.type === "step" && Number.isFinite(Number(job.progress.percent)) ? Number(job.progress.percent) : null;
      return { done: false, text: "Running…", detail: last || "", percent };
    }
    case "esriJobSucceeded":
      return { done: true, ok: true, text: name ? `Saved as ${name}.` : "Saved as a new layer." };
    case "esriJobCancelling":
      return { done: false, cancelling: true, text: "Cancelling… The server stops at its next checkpoint, usually within a few seconds." };
    case "esriJobCancelled":
      return { done: true, text: "Cancelled. Nothing was saved." };
    case "esriJobFailed":
      return { done: true, bad: true, text: `Not saved: ${last || "the server gave no reason."}` };
    default:
      return { done: false, text: "Sent…" };
  }
}

/**
 * The server's refusal as Studio says it. The REST answer names the calculator's InputNames, which a REST client chose;
 * here the one name is r, so the sentence says what to write instead.
 */
function rsvRefusalText(message) {
  const unknown = /Expression uses '([^']*)', which is none of its InputNames/.exec(message || "");
  if (unknown) return `The expression uses '${unknown[1]}'. Use r, numbers, + - * / and parentheses.`;
  const taken = /named '([^']*)' already exists/.exec(message || "");
  return taken ? `A layer named ${taken[1]} already exists. Choose another name.` : String(message || "");
}

/** The field a server refusal is about, when it names one this form has; else null. */
function rsvFieldOf(message, fn) {
  const m = String(message || "");
  if (/already exists|output ?name|outputName/i.test(m)) return "name";
  if (fn === "RasterCalculator" && /Expression|expression/.test(m)) return "Expression";
  if (fn === "Remap" && /InputRanges|OutputValues|Remap/.test(m)) return "Ranges";
  if (fn === "Hillshade") {
    for (const id of ["Azimuth", "Altitude", "ZFactor"]) if (m.includes(id)) return id;
  }
  return null;
}

/** The name after one that is now taken: dem_slope gives dem_slope_2, and dem_slope_2 gives dem_slope_3 (R5). */
function rsvNextName(name) {
  const m = /^(.*)_(\d+)$/.exec(String(name || ""));
  return m ? `${m[1]}_${Number(m[2]) + 1}` : `${name}_2`;
}

/** Elapsed seconds as m:ss, or h:mm:ss past an hour. */
function rsvClock(seconds) {
  const s = Math.max(0, Math.floor(seconds || 0));
  const two = n => String(n).padStart(2, "0");
  return s >= 3600 ? `${Math.floor(s / 3600)}:${two(Math.floor(s / 60) % 60)}:${two(s % 60)}` : `${Math.floor(s / 60)}:${two(s % 60)}`;
}

/** The meter's text beside the bar: "25%, 0:14", or the time alone while no percent is known. */
function rsvMeterText(state, now = Date.now()) {
  if (!state || state.done || !state.jobId) return "";
  const time = rsvClock((now - (state.since || now)) / 1000);
  const said = state.percent != null ? `${Math.round(state.percent)}%, ${time}` : time;
  return state.percent == null && state.detail ? `${said} · ${state.detail}` : said;
}

/** A refusal's sentence: the server's own, or one that says what to do when the server was not reached. */
function rsvFailureSaid(error) {
  return error && error.status ? `Not sent: ${rsvRefusalText(error.message)}` : "Could not reach the server. Try again.";
}

const rsvService = "/rest/services/System/RasterAnalysisTools/GPServer/GenerateRaster";

/** Polls in a row that may fail before the page stops asking about a job. */
const rsvPollTries = 3;

/** The job in flight or last finished, and what the form held, by image service; both outlive a redraw of the page. */
const rsvJobs = new Map();
const rsvForms = new Map();

function rsvFieldsHtml(fn, kept = {}) {
  const spec = rsvFunctions.find(f => f.id === fn) || rsvFunctions[0];
  return spec.fields.map(f => {
    const id = `rsvArg-${h(f.id)}`;
    const value = kept[f.id] ?? f.value;
    const hint = f.hint ? `<p class="hint" id="${id}-hint">${h(f.hint)}</p>` : "";
    const described = `aria-describedby="${f.hint ? `${id}-hint ` : ""}${id}-error"`;
    const control = f.multiline
      ? `<textarea id="${id}" data-rsv-arg="${h(f.id)}" rows="4" spellcheck="false" ${described}>${h(value)}</textarea>`
      : `<input id="${id}" data-rsv-arg="${h(f.id)}" value="${h(value)}" ${described}${
        f.numeric ? ' inputmode="decimal"' : ""}${f.code ? ' autocapitalize="off" autocomplete="off" spellcheck="false"' : ""}>`;
    return `
      <label for="${id}">${h(f.label)}</label>${hint}
      ${control}
      <p class="rsv-error" id="${id}-error" hidden></p>`;
  }).join("");
}

/** The status line's content for a job's state: a failure's lead in bold, and a link when it saved. */
function rsvStatusHtml(state) {
  if (!state) return "";
  const lead = state.bad ? /^(Not saved:|Not sent:)\s*/.exec(state.text) : null;
  const text = lead ? `<b>${h(lead[1])}</b> ${h(state.text.slice(lead[0].length))}` : h(state.text);
  const open = state.itemId
    ? ` <a href="#/item/${encodeURIComponent(state.itemId)}" id="rsvOpen">Open ${h(state.output || "it")}</a>`
    : state.ok ? ` <a href="#/content" id="rsvOpen">Find it in My content</a>` : "";
  return `${text}${open}`;
}

/**
 * Paints a job's state onto the panel on the page now, if that panel is this image service's. The page redraws its
 * head card with innerHTML, so the panel a job was started from may be gone; the one to paint is looked up each time.
 * @param {{dataset?: {item?: string}, querySelector: Function}|null} panel the current #rasterSaveHost
 * @param {string} name the image service the job was started from
 * @param {object} state the job's state
 */
function rsvPaint(panel, name, state) {
  if (!panel || panel.dataset?.item !== name) return false;
  const unfinished = !!(state && !state.done);
  const running = unfinished && !!state.jobId;
  // R1: the bar and "25%, 0:14" sit outside the live region; the bar is named by the status line.
  const meter = panel.querySelector("#rsvMeter");
  if (meter) meter.hidden = !running;
  const bar = panel.querySelector("#rsvBar");
  if (bar) {
    if (running && state.percent != null) { bar.max = 100; bar.value = state.percent; }
    else bar.removeAttribute?.("value");
  }
  const progress = panel.querySelector("#rsvProgress");
  if (progress) progress.textContent = rsvMeterText(state);
  panel.querySelector("#rsvPanel")?.setAttribute?.("aria-busy", unfinished ? "true" : "false");
  // R9: the name the running job writes is not edited under it.
  const field = panel.querySelector("#rsvName");
  if (field) field.readOnly = running;
  const says = panel.querySelector("#rsvSays");
  if (says) {
    const now = rsvStatusHtml(state);
    if (says.innerHTML !== now) says.innerHTML = now;
    says.classList?.toggle("rsv-bad", !!state?.bad);
  }
  const run = panel.querySelector("#rsvRun");
  if (run) {
    if (state && !state.done) run.setAttribute("aria-disabled", "true");
    else run.removeAttribute("aria-disabled");
  }
  // D-524: Cancel is there while a job the server knows is unfinished; busy (aria-disabled) once it has been asked.
  const cancel = panel.querySelector("#rsvCancel");
  if (cancel) {
    const shown = !!(state && !state.done && state.jobId);
    if (!shown && !cancel.hidden && typeof document !== "undefined" && document.activeElement === cancel) run?.focus?.();
    cancel.hidden = !shown;
    const pending = shown && !!(state.cancelling || state.asking);
    if (pending) cancel.setAttribute("aria-disabled", "true");
    else cancel.removeAttribute("aria-disabled");
    // R6: the button says what it is doing while the cancel is pending.
    const label = pending ? "Cancelling…" : "Cancel run";
    if (cancel.textContent !== label) cancel.textContent = label;
  }
  return true;
}

/**
 * The GenerateRaster job ids among /admin/jobs' answer that may still be running, newest first (the list's order).
 * @param {{jobs?: Array<{id: string, kind: string, subject?: string, status: string}>}} listed
 */
function rsvUnfinished(listed) {
  return (listed?.jobs || [])
    .filter(j => j.kind === "analysis.run" && j.subject === "GenerateRaster" && (j.status === "queued" || j.status === "running"))
    .map(j => `j${String(j.id).replace(/-/g, "")}`);
}

/** Whether a job's sent rasterFunction (its text) reads the image service with this qualified name. */
function rsvReads(sent, name) {
  let parsed;
  try { parsed = JSON.parse(sent); } catch { return false; }
  const wanted = `/rest/services/${name}/ImageServer`.toLowerCase();
  const found = [];
  (function walk(node) {
    if (Array.isArray(node)) node.forEach(walk);
    else if (node && typeof node === "object") {
      for (const [k, v] of Object.entries(node)) (k === "url" && typeof v === "string" ? found.push(v) : walk(v));
    }
  })(parsed);
  return found.some(u => {
    let p;
    try { p = new URL(u, "https://x.invalid").pathname; } catch { return false; }
    return p.replace(/\/+$/, "").toLowerCase() === wanted;
  });
}

/**
 * The form a job was sent with, read back from its inputs (R2): the function and its arguments as this form holds them,
 * or null when the job ran a function the form does not offer.
 * @param {string|undefined} sentFunction the job's rasterFunction input
 * @param {string|undefined} sentArguments the job's functionArguments input, when a REST client sent one
 */
function rsvFormOf(sentFunction, sentArguments) {
  let fn = null;
  let a = {};
  try {
    const parsed = JSON.parse(sentFunction);
    if (parsed && typeof parsed === "object") { fn = parsed.rasterFunction; a = parsed.rasterFunctionArguments || {}; }
    else fn = String(parsed);
  } catch { fn = sentFunction ? String(sentFunction) : null; }
  if (!a || !Object.keys(a).length) { try { a = JSON.parse(sentArguments) || {}; } catch { a = {}; } }
  const spec = rsvFunctions.find(f => f.id === fn);
  if (!spec) return null;
  const args = {};
  if (fn === "Hillshade") for (const f of spec.fields) { if (a[f.id] != null) args[f.id] = String(a[f.id]); }
  if (fn === "Remap" && Array.isArray(a.InputRanges) && Array.isArray(a.OutputValues)) {
    args.Ranges = a.OutputValues.map((v, i) => `${a.InputRanges[2 * i]} ${a.InputRanges[2 * i + 1]} ${v}`).join("\n");
  }
  if (fn === "RasterCalculator" && a.Expression != null) args.Expression = String(a.Expression);
  return { fn, args };
}

/** A function's short name for a sentence: its label without the bracket. */
const rsvShort = fn => (rsvFunctions.find(f => f.id === fn)?.label || fn || "raster").replace(/\s*\(.*\)$/, "");

/** The image services whose page has already asked the server for a run started before the page was loaded. */
const rsvLooked = new Set();

/**
 * D-524: after a full reload the page has no job in memory, so it asks the server for the caller's unfinished
 * GenerateRaster jobs (its own, even for an administrator) and follows the newest one that reads this image service. Asked once per image service per page.
 * @param {string} name the image service
 * @param {{api?: Function, follow?: Function}} deps replaced in tests
 * @returns {Promise<string|null>} the job followed, if any
 */
async function rsvResume(name, deps = {}) {
  if (rsvJobs.has(name) || rsvLooked.has(name)) return null;
  rsvLooked.add(name);
  const ask = deps.api || api;
  const follow = deps.follow || rsvFollow;
  try {
    const listed = await ask("/admin/jobs?running=true&mine=true");
    // When each started, so the elapsed time after a reload is the job's, not the page's.
    const started = new Map((listed?.jobs || []).map(j => [`j${String(j.id).replace(/-/g, "")}`, Date.parse(j.started || j.created || "")]));
    for (const id of rsvUnfinished(listed)) {
      // Studio sends the input inside rasterFunction; a REST client may send it in functionArguments, which a job not
      // given one refuses — so each is asked on its own and a refusal is only "not this one".
      const input = async param => (await Promise.resolve(ask(`${rsvService}/jobs/${id}/inputs/${param}?f=json`)).catch(() => null))?.value;
      const sentFunction = await input("rasterFunction");
      const sentArguments = await input("functionArguments");
      if (!rsvReads(sentFunction, name) && !rsvReads(sentArguments, name)) continue;
      if (rsvJobs.has(name)) return null;
      const out = await Promise.resolve(ask(`${rsvService}/jobs/${id}/inputs/outputName?f=json`)).catch(() => null);
      let output = null;
      try { output = JSON.parse(out?.value)?.serviceProperties?.name || null; } catch { /* a name sent as plain text */ }
      output = output || (typeof out?.value === "string" ? out.value : "");
      // R2: the form shows what the job was sent with, and the line says which run it found.
      const form = rsvFormOf(sentFunction, sentArguments);
      if (form) rsvForms.set(name, { open: true, fn: form.fn, args: form.args, name: output });
      const since = started.get(id);
      follow(name, id, output, {
        ...deps,
        since: Number.isFinite(since) ? since : undefined,
        text: `Found your ${rsvShort(form?.fn)} run${output ? `, writing ${output}` : ""}. It is still running.`,
      });
      return id;
    }
  } catch {
    // Nothing found is the same as nothing running: the form is offered, and My content still shows what finishes.
  }
  return null;
}

/**
 * Asks the server to cancel the job this panel follows (ArcGIS's documented jobs/{id}/cancel). The run stops at its
 * next block; the poll says when it has.
 */
async function rsvCancel(name, deps = {}) {
  const ask = deps.api || api;
  const panel = deps.panel || (() => document.getElementById("rasterSaveHost"));
  const state = rsvJobs.get(name);
  if (!state || state.done || !state.jobId || state.cancelling || state.asking) return state || null;
  state.asking = true;
  rsvPaint(panel(), name, state);
  try {
    const answer = await ask(`${rsvService}/jobs/${encodeURIComponent(state.jobId)}/cancel`, {
      method: "POST", body: new URLSearchParams({ f: "json" }),
    });
    if (answer?.error) throw Object.assign(new Error(answer.error.message), { status: answer.error.code || 400 });
    if (!state.done) Object.assign(state, rsvJobSaid(answer));
  } catch (e) {
    if (!state.done) state.text = e && e.status ? `Not cancelled: ${e.message}` : "Could not reach the server to cancel. Try again.";
  } finally {
    state.asking = false;
  }
  rsvPaint(panel(), name, state);
  return state;
}

/** Marks the field a refusal is about, says why under it and moves focus there; clears every other mark. */
function rsvMark(host, field, message) {
  for (const el of host.querySelectorAll("[aria-invalid]")) el.removeAttribute("aria-invalid");
  for (const el of host.querySelectorAll(".rsv-error")) { el.hidden = true; el.textContent = ""; }
  if (!field) return false;
  const control = host.querySelector(field === "name" ? "#rsvName" : `[data-rsv-arg="${field}"]`);
  const error = control && host.querySelector(`#${control.id}-error`);
  if (!control || !error) return false;
  control.setAttribute("aria-invalid", "true");
  error.textContent = message;
  error.hidden = false;
  control.focus();
  return true;
}

/**
 * The panel, drawn into the host the service page gives it. Called again whenever that page is redrawn.
 * @param {HTMLElement} host the page's #rasterSaveHost
 * @param {object} item the image service's item
 * @param {string|null} focused the id of the control that held focus before the page rebuilt the host
 */
function rasterSaveDraw(host, item, focused = null) {
  // `focused` is the id, or {id, start, end} with the caret of a text field (M1).
  const caret = focused && typeof focused === "object" ? focused : { id: focused };
  if (!host || !item || typeof document === "undefined") return;
  const job = rsvJobs.get(item.name);
  const kept = rsvForms.get(item.name) || {};
  const fn = kept.fn || rsvFunctions[0].id;
  const base = String(item.name).split("/").pop();
  const running = !!job && !job.done;
  host.dataset.item = item.name;

  host.innerHTML = `
    <details class="rsv" id="rsvPanel"${kept.open ?? running ? " open" : ""}>
      <summary>Save as new layer</summary>
      <p class="hint">Runs a raster function over this image service on the server and saves the result as a new
        imagery layer in your content. If you leave this page, the layer appears in My content when it finishes.</p>
      <form id="rsvForm" novalidate>
        <label for="rsvFunction">Function</label>
        <select id="rsvFunction">${rsvFunctions.map(f =>
          `<option value="${h(f.id)}"${f.id === fn ? " selected" : ""}>${h(f.label)}</option>`).join("")}</select>
        <div id="rsvArgs">${rsvFieldsHtml(fn, kept.args)}</div>
        <label for="rsvName">New layer name</label>
        <input id="rsvName" value="${h(kept.name ?? `${base}_result`)}" maxlength="40" autocomplete="off"
          aria-describedby="rsvName-error">
        <p class="rsv-error" id="rsvName-error" hidden></p>
        <p class="rsv-actions"><button type="submit" class="btn primary" id="rsvRun">Run and save</button>
          <button type="button" class="btn" id="rsvCancel" hidden>Cancel run</button></p>
      </form>
      <p class="hint" id="rsvSays" role="status" aria-live="polite"></p>
      <div class="rsv-meter" id="rsvMeter" hidden>
        <progress id="rsvBar" max="100" aria-labelledby="rsvSays"></progress>
        <span class="hint" id="rsvProgress"></span>
      </div>
    </details>`;

  rsvPaint(host, item.name, job);
  if (!job && !rsvLooked.has(item.name)) {
    // R8: until the server has said whether a run is going, Run waits and the panel says why.
    rsvPaint(host, item.name, { done: false, checking: true, text: "Checking for a run you already started…" });
    rsvResume(item.name).then(found => {
      const now = document.getElementById("rasterSaveHost");
      if (!now || now.dataset.item !== item.name) return;
      if (found) {
        // Drawn again with the job's own form; the control that had focus keeps it.
        const active = document.activeElement?.closest?.("#rasterSaveHost") ? document.activeElement.id : null;
        rasterSaveDraw(now, item, active);
      } else if (!rsvJobs.has(item.name)) {
        rsvPaint(now, item.name, null);
      }
    });
  }
  const back = caret.id ? host.querySelector(`#${CSS.escape(caret.id)}`) : null;
  if (back) {
    back.focus();
    if (caret.start != null && typeof back.setSelectionRange === "function") {
      try { back.setSelectionRange(caret.start, caret.end ?? caret.start); } catch { /* not a text field */ }
    }
  }

  const pick = document.getElementById("rsvFunction");
  const remember = () => {
    const args = {};
    for (const el of host.querySelectorAll("[data-rsv-arg]")) args[el.dataset.rsvArg] = el.value;
    rsvForms.set(item.name, {
      open: document.getElementById("rsvPanel").open, fn: pick.value, args, name: document.getElementById("rsvName").value,
    });
    return args;
  };

  pick.addEventListener("change", () => {
    document.getElementById("rsvArgs").innerHTML = rsvFieldsHtml(pick.value);
    remember();
  });
  host.querySelector("#rsvForm").addEventListener("input", event => {
    if (event.target.getAttribute("aria-invalid")) rsvMark(host, null);
    // A refusal that was never a job goes once the reader changes the form (M2).
    const was = rsvJobs.get(item.name);
    if (was && was.bad && !was.jobId) {
      rsvJobs.delete(item.name);
      rsvPaint(host, item.name, null);
    }
    remember();
  });
  document.getElementById("rsvPanel").addEventListener("toggle", remember);
  document.getElementById("rsvCancel").addEventListener("click", () => {
    if (document.getElementById("rsvCancel").getAttribute("aria-disabled") === "true") return;
    rsvCancel(item.name);
  });

  document.getElementById("rsvForm").addEventListener("submit", async event => {
    event.preventDefault();
    const says = document.getElementById("rsvSays");
    // aria-disabled rather than disabled while it runs: a disabled button drops the focus it holds to the page.
    const run = document.getElementById("rsvRun");
    if (run.getAttribute("aria-disabled") === "true") {
      says.textContent = rsvJobs.has(item.name)
        ? "It is still running; this line says when it has finished."
        : "Checking for a run you already started…";
      return;
    }

    const args = remember();
    const name = document.getElementById("rsvName").value.trim();
    const serviceUrl = `${location.origin}/rest/services/${item.name}/ImageServer`;
    const built = rsvRequest(pick.value, args, serviceUrl, name);
    rsvMark(host, null);
    if (built.error) {
      rsvJobs.delete(item.name);
      rsvPaint(host, item.name, null);
      if (!rsvMark(host, built.field, built.error)) rsvPaint(host, item.name, { done: true, bad: true, text: `Not sent: ${built.error}` });
      return;
    }

    rsvPaint(host, item.name, { done: false, text: "Sending…" });
    try {
      const sent = await api(`${rsvService}/submitJob`, { method: "POST", body: new URLSearchParams(built.form) });
      if (sent?.error) throw Object.assign(new Error(sent.error.message), { status: sent.error.code || 400 });
      rsvFollow(item.name, sent.jobId, name.replace(/ /g, "_"));
    } catch (e) {
      const field = e && e.status ? rsvFieldOf(e.message, pick.value) : null;
      // A refusal about a field is said under the field; the status line only points there, so it is heard once (M3).
      const label = field === "name" ? "New layer name"
        : field ? (rsvFunctions.find(f => f.id === pick.value)?.fields.find(x => x.id === field)?.label || field) : null;
      const said = field ? `Not sent: see ${label}.` : rsvFailureSaid(e);
      const state = { done: true, bad: true, text: said };
      rsvJobs.set(item.name, state);
      rsvPaint(host, item.name, state);
      // A refusal about one of this form's fields is said under that field too, and focus goes there.
      if (field) rsvMark(host, field, rsvRefusalText(e.message));
    }
  });
}

/**
 * Asks for the job every two seconds until it finishes. Its state lives in rsvJobs, not on the panel it was started
 * from, and each poll paints whichever panel for the same image service the page shows now.
 * @param {string} name the image service the job was started from
 * @param {string} jobId the job
 * @param {string} output the new layer's name, for the sentence that says it saved
 * @param {{api?: Function, wait?: Function, panel?: Function, text?: string}} deps what to ask with, how to wait and where
 *   the panel is (the page's own by default, replaced in tests), and the first sentence when it is not "Sent…"
 */
async function rsvFollow(name, jobId, output, deps = {}) {
  const ask = deps.api || api;
  const wait = deps.wait || (() => new Promise(r => setTimeout(r, 2000)));
  const panel = deps.panel || (() => document.getElementById("rasterSaveHost"));
  // `keep`: a found run's sentence stays while it runs, rather than turning into "Running…" at the first poll (R2).
  const state = { jobId, output, since: deps.since || Date.now(), done: false, text: deps.text || "Sent…", keep: !!deps.text };
  rsvJobs.set(name, state);
  rsvPaint(panel(), name, state);
  let failures = 0;

  while (!state.done) {
    await wait();
    try {
      const said = rsvJobSaid(await ask(`${rsvService}/jobs/${encodeURIComponent(jobId)}?f=json`), output);
      failures = 0;
      if (state.keep && !said.done && !said.cancelling) said.text = state.text;
      Object.assign(state, { bad: false }, said);
      if (said.ok) {
        const result = await Promise.resolve(ask(`${rsvService}/jobs/${encodeURIComponent(jobId)}/results/outRaster?f=json`))
          .catch(() => null);
        state.itemId = result?.value?.itemId || null;
      }
    } catch {
      // A poll that fails says nothing about the job, which may still finish; three in a row and the page stops asking.
      if (++failures >= rsvPollTries) {
        Object.assign(state, {
          done: true, bad: false, text: "Lost contact with the job. It may still finish; look in My content in a few minutes.",
        });
      }
    }

    // Only the status line and the button change, and the line only when what it says changes, so a screen reader
    // does not hear the same sentence every two seconds and focus stays where the reader left it.
    rsvPaint(panel(), name, state);
    if (state.ok) rsvSaved(panel(), name, output);
  }
  return state;
}

/**
 * R5: after a save the link to the new layer takes the focus (when the reader was in the panel or nowhere), and the name
 * field offers a free name, so a second run is not refused for the first one's.
 */
function rsvSaved(panel, name, output) {
  const kept = rsvForms.get(name) || {};
  const next = rsvNextName(output || kept.name || "result");
  rsvForms.set(name, { ...kept, name: next });
  if (!panel || panel.dataset?.item !== name) return;
  const field = panel.querySelector("#rsvName");
  if (field) field.value = next;
  const open = panel.querySelector("#rsvOpen");
  const active = typeof document !== "undefined" ? document.activeElement : null;
  if (open && (!active || active === document.body || panel.contains?.(active))) open.focus?.();
}

if (typeof module !== "undefined") {
  module.exports = {
    rsvFunctions, rsvNameProblem, rsvRanges, rsvRequest, rsvJobSaid, rsvFailureSaid, rsvStatusHtml, rsvFieldsHtml,
    rsvRefusalText, rsvFieldOf, rsvPaint, rsvFollow, rsvJobs, rsvUnfinished, rsvReads, rsvResume, rsvCancel, rsvLooked, rsvService, rsvFormOf, rsvShort, rsvNextName, rsvClock,
    rsvMeterText, rsvForms, rsvSaved,
  };
}
