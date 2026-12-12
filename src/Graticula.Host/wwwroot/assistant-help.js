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

  /** The XLSForm types the form helper may add — the ones its instruction names. */
  const ASST_HELP_FORM_TYPES = new Set(["text", "integer", "decimal", "date", "dateTime", "select_one", "select_multiple",
    "geopoint", "geotrace", "geoshape", "note", "image"]);

  /** An identifier from any text: letters, digits and underscores, starting with a letter. */
  function asstHelpName(text, fallback) {
    let name = String(text || "").replace(/\u0131/g, "i").normalize("NFKD").replace(/[\u0300-\u036f]/g, "").replace(/[^A-Za-z0-9_]+/g, "_")
      .replace(/^_+|_+$/g, "").slice(0, 60);
    if (!/^[A-Za-z]/.test(name)) name = name ? `q_${name}` : fallback;
    return name;
  }

  /**
   * The form helper's answer made safe to add: known types only, a label on each, names unique against the form's and
   * each other's, choices named and unique within their question. What it cannot use it counts as skipped, never guesses.
   * taken: the names the form already uses (case is ignored, as XLSForm's names are matched).
   */
  function asstHelpQuestions(answer, taken) {
    const used = new Set([...(taken || [])].map(n => String(n).toLowerCase()));
    const unique = base => {
      let name = base;
      for (let i = 2; used.has(name.toLowerCase()); i++) name = `${base}_${i}`;
      used.add(name.toLowerCase());
      return name;
    };
    const questions = [];
    let skipped = 0;
    for (const raw of Array.isArray(answer) ? answer : []) {
      const type = raw && typeof raw === "object" ? String(raw.type || "").trim() : "";
      const label = raw && String(raw.label || "").trim();
      if (!ASST_HELP_FORM_TYPES.has(type) || !label) { skipped++; continue; }
      const question = { type, name: unique(asstHelpName(raw.name || label, "question")), label };
      if (raw.hint) question.hint = String(raw.hint).trim();
      if (raw.required === true || raw.required === "yes") question.required = true;
      if (type === "select_one" || type === "select_multiple") {
        const names = new Set();
        question.choices = (Array.isArray(raw.choices) ? raw.choices : []).map((c, i) => {
          const choiceLabel = String((c && (c.label ?? c.name)) ?? c ?? "").trim();
          if (!choiceLabel) return null;
          let name = asstHelpName((c && c.name) || choiceLabel, `choice_${i + 1}`);
          for (let n = 2; names.has(name.toLowerCase()); n++) name = `${name}_${n}`;
          names.add(name.toLowerCase());
          return { name, label: choiceLabel };
        }).filter(Boolean);
        if (!question.choices.length) { skipped++; used.delete(question.name.toLowerCase()); continue; }
      }
      questions.push(question);
    }
    return { questions, skipped };
  }

  /**
   * The details helper's description as the plain text Studio's description boxes hold and show (they escape what they
   * show, so markup would be read as text): paragraphs apart by a blank line, list items as "- ", entities read.
   */
  function asstHelpPlain(html) {
    const text = String(html || "")
      .replace(/\r/g, "")
      .replace(/<\s*li[^>]*>/gi, "\n- ")
      .replace(/<\s*br\s*\/?>/gi, "\n")
      .replace(/<\s*\/\s*(p|ul|ol|div|h[1-6])\s*>/gi, "\n\n")
      .replace(/<[^>]*>/g, "")
      .replace(/&nbsp;/g, " ").replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&quot;/g, '"').replace(/&#39;/g, "'")
      .replace(/&amp;/g, "&");
    return text.split("\n").map(l => l.replace(/[ \t]+/g, " ").trim()).join("\n").replace(/\n{3,}/g, "\n\n").trim();
  }

  /** The details helper's answer as the fields take it: each only when it is there and of its kind. */
  function asstHelpDetails(answer) {
    const json = answer && answer.json && typeof answer.json === "object" && !Array.isArray(answer.json) ? answer.json : {};
    const out = {};
    if (typeof json.title === "string" && json.title.trim()) out.title = json.title.trim().slice(0, 250);
    if (typeof json.snippet === "string" && json.snippet.trim()) out.snippet = json.snippet.trim().slice(0, 250);
    if (typeof json.description === "string" && json.description.trim()) out.description = asstHelpPlain(json.description);
    if (Array.isArray(json.tags)) {
      const tags = [...new Set(json.tags.map(t => String(t).replace(/,/g, " ").trim()).filter(Boolean))].slice(0, 20);
      if (tags.length) out.tags = tags.join(", ");
    }
    return out;
  }

  const pure = { asstHelpBody, asstHelpDoneWords, asstHelpQuestions, asstHelpName, asstHelpPlain, asstHelpDetails, ASST_HELP_LABELS };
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
   * fields — without it the answer's text goes into the field — and may return the words the status line says; after, the element to put the button after (the field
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
        // A screen may need to read something first (a layer's fields), so its account may be a promise.
        try { context = (options.context && await options.context()) || {}; } catch { context = {}; }
        const answer = await asstHelpApi("/content/assistant/help", {
          method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify(asstHelpBody(options.place, ask.value, context)),
        });
        let said = null;
        if (options.apply) {
          before = typeof options.snapshot === "function" ? options.snapshot() : null;
          said = options.apply(answer);
        } else {
          before = field.value;
          field.value = answer.text || "";
          field.dispatchEvent(new Event("input", { bubbles: true }));
          field.dispatchEvent(new Event("change", { bubbles: true }));
        }
        undo.hidden = before === null || (options.apply && typeof options.restore !== "function");
        say(typeof said === "string" ? said : asstHelpDoneWords(options.place, answer));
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

  /**
   * Suggest beside an item's details editor (ADR-348 §4). fields: the inputs by what they hold — title, snippet,
   * description, tags (comma-separated) — any of them absent; after, where the button goes; context () → the item as
   * the screen knows it. Fills the fields it has an answer for, says which, and Undo puts every one of them back.
   */
  function asstHelpDetailsAttach(fields, options) {
    const present = Object.entries(fields || {}).filter(([, el]) => el);
    if (!present.length) return;
    asstHelpAttach(options.after || present[0][1], {
      place: "details",
      context: options.context,
      after: options.after,
      snapshot: () => Object.fromEntries(present.map(([k, el]) => [k, el.value])),
      restore: kept => {
        for (const [k, el] of present) {
          el.value = kept[k];
          el.dispatchEvent(new Event("input", { bubbles: true }));
        }
      },
      apply: answer => {
        const got = asstHelpDetails(answer);
        const filled = [];
        for (const [k, el] of present) {
          if (got[k] === undefined) continue;
          el.value = el.maxLength > 0 ? got[k].slice(0, el.maxLength) : got[k];
          el.dispatchEvent(new Event("input", { bubbles: true }));
          filled.push(k === "snippet" ? "summary" : k);
        }
        if (!filled.length) throw new Error("The assistant suggested nothing these fields take. Try again.");
        return `Suggested the ${filled.join(", ").replace(/, ([^,]*)$/, " and $1")}. Check each before you save; Undo puts them back.`;
      },
    });
  }

  root.asstHelpAttach = asstHelpAttach;
  root.asstHelpDetailsAttach = asstHelpDetailsAttach;
  root.asstHelpQuestions = asstHelpQuestions;
  root.asstHelpForget = asstHelpForget;
})(typeof globalThis !== "undefined" ? globalThis : this);
