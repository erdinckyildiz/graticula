/*
  The small helpers beside a field — ADR-348 §4: a form's questions, an Arcade expression, a filter, an item's details.
  A screen calls asstHelpAttach(field, options) once per field; the button appears only when the organization has given
  that place a connection and the member's role allows the assistant, so a place that is off shows nothing. The answer
  is written into the field (or handed to the screen, for the helpers that answer JSON), the screen's own checks run on
  it as on anything typed, and nothing is saved until the user saves. Undo puts back what the field held.

  Its own file, and every name in it starts with `asstHelp`: Studio's and Map Viewer's classic scripts share one
  namespace. It works on both pages, so it carries its own few style rules rather than depending on either sheet.
*/
(function (root) {
  "use strict";

  const ASST_HELP_LABELS = {
    form: { button: "Write questions with the assistant", ask: "Describe the questions to add", go: "Write" },
    arcade: { button: "Write with the assistant", ask: "Describe what the expression should give", go: "Write" },
    filter: { button: "Write with the assistant", ask: "Describe which features to keep", go: "Write" },
    details: { button: "Suggest with the assistant", ask: "Anything to say about it (optional)", go: "Suggest" },
  };

  /** The body of a helper's request. */
  function asstHelpBody(place, request, context) {
    const body = { place, request: String(request || "").trim() };
    if (context && typeof context === "object" && Object.keys(context).length) body.context = context;
    return body;
  }

  /** What the status line says once a helper has answered. */
  function asstHelpDoneWords(place, answer) {
    const cut = answer && answer.truncated ? " It was cut off at its length limit." : "";
    if (place === "form") {
      const n = Array.isArray(answer && answer.json) ? answer.json.length : 0;
      return `${n === 1 ? "1 question" : `${n} questions`} added. Check them before you save.${cut}`;
    }
    if (place === "details") return `Suggested. Check each field before you save.${cut}`;
    return `Written. Check it before you save.${cut}`;
  }

  const pure = { asstHelpBody, asstHelpDoneWords, ASST_HELP_LABELS };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  let asstHelpPlaces = null;

  /** The page's own request helper: Studio's api(), or a fetch with the tab's token for pages without one. */
  async function asstHelpApi(path, options = {}) {
    if (typeof root.api === "function") return root.api(path, options);
    const headers = { ...(options.headers || {}) };
    let token = null;
    try { token = sessionStorage.getItem("gis-token"); } catch { /* storage refused */ }
    if (token) headers.Authorization = "Bearer " + token;
    const response = await fetch(path, { ...options, headers });
    const text = await response.text();
    let body = null;
    try { body = text ? JSON.parse(text) : null; } catch { /* not json */ }
    if (!response.ok) {
      const failure = new Error((body && body.error && body.error.message) || `${response.status} ${path}`);
      failure.status = response.status;
      failure.details = (body && body.error && body.error.details) || [];
      throw failure;
    }
    return body;
  }

  /** Which places are on for this member, asked once per page. */
  function asstHelpReady() {
    if (!asstHelpPlaces) {
      asstHelpPlaces = asstHelpApi("/content/assistant").then(a => (a && a.places) || {}).catch(() => ({}));
    }
    return asstHelpPlaces;
  }

  /** Forgets what was asked, so a setting just saved shows or hides the buttons. */
  function asstHelpForget() { asstHelpPlaces = null; }

  function asstHelpStyle() {
    if (document.getElementById("asstHelpStyle")) return;
    const style = document.createElement("style");
    style.id = "asstHelpStyle";
    style.textContent = `
      .assthelp-open { margin-top: 4px; font-size: 12.5px; min-block-size: 24px; padding: 0 8px; }
      .assthelp { margin-top: 6px; padding: 8px; border: 1px solid var(--rule, #c9ced6); border-radius: var(--round, 6px);
        display: grid; gap: 6px; max-width: 560px; }
      .assthelp label { font-size: 12.5px; font-weight: 600; }
      .assthelp textarea { width: 100%; box-sizing: border-box; min-height: 3.2em; font: inherit; }
      .assthelp-row { display: flex; flex-wrap: wrap; gap: 6px; }
      .assthelp-says { margin: 0; font-size: 12.5px; }
      .assthelp-says.bad { color: var(--bad, #b3261e); }
      .assthelp-note { margin: 0; font-size: 12px; opacity: .8; }`;
    document.head.append(style);
  }

  let asstHelpCount = 0;

  /**
   * Puts a helper's button after a field.
   * options: place ("form" | "arcade" | "filter" | "details"), context () → object, the screen's account of what the
   * helper needs (fields, profile, the item); apply (answer) → void, for the helpers that answer JSON or fill several
   * fields — without it the answer's text goes into the field; after, the element to put the button after (the field
   * by default). Returns nothing; the button appears when the place is on.
   */
  async function asstHelpAttach(field, options) {
    if (!field || !options || !ASST_HELP_LABELS[options.place]) return;
    if (field.dataset.asstHelp) return;
    field.dataset.asstHelp = options.place;
    const places = await asstHelpReady();
    if (!places[options.place] || !field.isConnected) return;
    asstHelpStyle();
    const words = ASST_HELP_LABELS[options.place];
    const n = ++asstHelpCount;
    const open = document.createElement("button");
    open.type = "button";
    open.className = "assthelp-open";
    open.textContent = words.button;
    open.setAttribute("aria-expanded", "false");
    open.setAttribute("aria-controls", `asstHelp${n}`);
    (options.after || field).after(open);

    const box = document.createElement("div");
    box.className = "assthelp";
    box.id = `asstHelp${n}`;
    box.hidden = true;
    box.setAttribute("role", "group");
    box.setAttribute("aria-label", words.button);
    box.innerHTML = `
      <label for="asstHelpAsk${n}">${words.ask}</label>
      <textarea id="asstHelpAsk${n}" rows="2"></textarea>
      <div class="assthelp-row">
        <button type="button" class="primary" data-go>${words.go}</button>
        <button type="button" data-undo hidden>Undo</button>
        <button type="button" data-close>Close</button>
      </div>
      <p class="assthelp-says" role="status" aria-live="polite"></p>
      <p class="assthelp-note">Sent to your organization's AI provider with what this screen shows. It writes a draft; nothing is saved until you save.</p>`;
    open.after(box);
    const ask = box.querySelector("textarea");
    const go = box.querySelector("[data-go]");
    const undo = box.querySelector("[data-undo]");
    const says = box.querySelector(".assthelp-says");
    let before = null;
    let busy = false;

    const say = (text, bad = false) => {
      says.textContent = "";
      says.classList.toggle("bad", !!bad);
      if (text) setTimeout(() => { says.textContent = text; }, 30);
    };
    const toggle = show => {
      box.hidden = !show;
      open.setAttribute("aria-expanded", String(show));
      if (show) ask.focus(); else open.focus();
    };

    open.addEventListener("click", () => toggle(box.hidden));
    box.querySelector("[data-close]").addEventListener("click", () => toggle(false));
    box.addEventListener("keydown", event => {
      if (event.key === "Escape") { event.preventDefault(); event.stopPropagation(); toggle(false); }
      else if (event.key === "Enter" && !event.shiftKey && event.target === ask) { event.preventDefault(); go.click(); }
    });

    go.addEventListener("click", async () => {
      if (busy) return;
      if (!ask.value.trim() && options.place !== "details") { say("Describe what to write first.", true); ask.focus(); return; }
      busy = true;
      go.setAttribute("aria-disabled", "true");
      box.setAttribute("aria-busy", "true");
      say("Writing…");
      try {
        let context = {};
        try { context = (options.context && options.context()) || {}; } catch { context = {}; }
        const answer = await asstHelpApi("/content/assistant/help", {
          method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify(asstHelpBody(options.place, ask.value, context)),
        });
        if (options.apply) {
          before = typeof options.snapshot === "function" ? options.snapshot() : null;
          options.apply(answer);
        } else {
          before = field.value;
          field.value = answer.text || "";
          field.dispatchEvent(new Event("input", { bubbles: true }));
          field.dispatchEvent(new Event("change", { bubbles: true }));
        }
        undo.hidden = before === null || (options.apply && typeof options.restore !== "function");
        say(asstHelpDoneWords(options.place, answer));
      } catch (e) {
        say(e && e.message ? e.message : "The assistant could not be reached. Try again.", true);
      } finally {
        busy = false;
        go.removeAttribute("aria-disabled");
        box.removeAttribute("aria-busy");
      }
    });

    undo.addEventListener("click", () => {
      if (before === null) return;
      if (options.apply) options.restore(before);
      else {
        field.value = before;
        field.dispatchEvent(new Event("input", { bubbles: true }));
        field.dispatchEvent(new Event("change", { bubbles: true }));
      }
      before = null;
      undo.hidden = true;
      say("Put back as it was.");
      field.focus?.();
    });
  }

  root.asstHelpAttach = asstHelpAttach;
  root.asstHelpForget = asstHelpForget;
})(typeof globalThis !== "undefined" ? globalThis : this);
