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

  /** A sentence with its values, in the reader's language (ADR-349); as written without i18n.js. */
  const asstHelpT = (key, ...values) => (typeof GraticulaI18n !== "undefined" && GraticulaI18n.t ? GraticulaI18n.t(key, ...values)
    : String(key).replace(/\{(\d+)\}/g, (m, i) => values[Number(i)] ?? m));

  /** The body of a helper's request. */
  function asstHelpBody(place, request, context) {
    const body = { place, request: String(request || "").trim() };
    if (context && typeof context === "object" && Object.keys(context).length) body.context = context;
    return body;
  }

  /** What the status line says once a helper has answered. */
  function asstHelpDoneWords(place, answer) {
    const cut = answer && answer.truncated ? ` ${asstHelpT("It was cut off at its length limit.")}` : "";
    if (place === "form") {
      const n = Array.isArray(answer && answer.json) ? answer.json.length : 0;
      return (n === 1 ? asstHelpT("1 question added. Check it before you save.") : asstHelpT("{0} questions added. Check them before you save.", n)) + cut;
    }
    if (place === "details") return asstHelpT("Suggested. Check each field before you save.") + cut;
    return asstHelpT("Written. Check it before you save.") + cut;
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
    // The session token stays on this server: an address on another origin goes without it, and without cookies.
    let own = false;
    try { own = new URL(path, location.href).origin === location.origin; } catch { /* not an address */ }
    if (token && own) headers.Authorization = "Bearer " + token;
    const response = await fetch(path, own ? { ...options, headers } : { ...options, headers, credentials: "omit" });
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
    // Studio's tokens where the page has them (Map Viewer has fewer: the fallbacks are its values). ux review 2026-12-12:
    // the error colour is --alert, which each theme sets, so it reads in dark as in light.
    style.textContent = `
      .assthelp-open { margin-top: var(--gap-1, 4px); font-size: var(--t-small, 13.5px); min-block-size: 32px; padding: 0 var(--gap-2, 8px); }
      .assthelp { margin-block: var(--gap-2, 8px); padding: var(--gap-2, 8px); border: 1px solid var(--rule, #c9ced6); border-radius: var(--round, 5px);
        display: grid; gap: var(--gap-2, 8px); max-width: 35rem; }
      .assthelp label { font-size: var(--t-small, 13.5px); font-weight: 600; }
      .assthelp textarea { width: 100%; box-sizing: border-box; min-height: 3.2em; font: inherit; }
      .assthelp-row { display: flex; flex-wrap: wrap; gap: var(--gap-2, 8px); }
      .assthelp [aria-disabled="true"] { opacity: .45; cursor: progress; }
      .assthelp-says { margin: 0; font-size: var(--t-small, 13.5px); }
      .assthelp-says.bad { color: var(--alert, #a5342a); }
      .assthelp-note { margin: 0; font-size: var(--t-small, 13.5px); color: var(--muted, #566275); }
      /* Dashed, and not while the field has the focus: the focus ring is the solid one (ux review 2026-12-27). */
      .assthelp-suggested:not(:focus-visible) { outline: 2px dashed var(--accent, #1f6feb); outline-offset: 1px; }
      /* What the focus or the page is moved to clears the pinned bar (WCAG 2.4.11 at 390 px). */
      .assthelp-open, .assthelp, .assthelp *, .assthelp-field { scroll-margin-block: 72px 8px; }`;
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
    field.classList.add("assthelp-field");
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
    const askWords = options.ask || words.ask;
    box.innerHTML = `
      <label for="asstHelpAsk${n}"></label>
      <textarea id="asstHelpAsk${n}" rows="2" aria-describedby="asstHelpKeys${n}"></textarea>
      <div class="assthelp-row">
        <button type="button" class="primary" data-go>${words.go}</button>
        <button type="button" data-undo hidden>Undo</button>
        <button type="button" data-close>Close</button>
      </div>
      <p class="assthelp-says" id="asstHelpSays${n}" role="status" aria-live="polite"></p>
      <p class="assthelp-note"><span id="asstHelpKeys${n}">Enter sends; Shift+Enter starts a new line.</span> Sent to your organization's AI provider with what this screen shows. It writes a draft; nothing is saved until you save.</p>`;
    box.querySelector("label").textContent = askWords;
    open.after(box);
    const ask = box.querySelector("textarea");
    const go = box.querySelector("[data-go]");
    const undo = box.querySelector("[data-undo]");
    const says = box.querySelector(".assthelp-says");
    let before = null;
    let busy = false;
    let sayTimer = 0;

    const say = (text, bad = false) => {
      clearTimeout(sayTimer);
      says.textContent = "";
      says.classList.toggle("bad", !!bad);
      // An error is the field's: tied to it and marked, until the person writes again.
      if (bad) {
        ask.setAttribute("aria-invalid", "true");
        ask.setAttribute("aria-describedby", `asstHelpSays${n} asstHelpKeys${n}`);
      } else {
        ask.removeAttribute("aria-invalid");
        ask.setAttribute("aria-describedby", `asstHelpKeys${n}`);
      }
      // Seen as well as heard: on a short screen the line is under the fold (ux review 2026-12-27).
      if (text) sayTimer = setTimeout(() => {
        says.textContent = text;
        // On the next frame, once the page has put it in the reader's language: the English fits one line, German two.
        requestAnimationFrame(() => { if (box.contains(document.activeElement)) says.scrollIntoView({ block: "nearest" }); });
      }, 30);
    };
    ask.addEventListener("input", () => {
      if (ask.getAttribute("aria-invalid")) { ask.removeAttribute("aria-invalid"); ask.setAttribute("aria-describedby", `asstHelpKeys${n}`); }
    });
    const toggle = show => {
      box.hidden = !show;
      open.setAttribute("aria-expanded", String(show));
      if (show) { ask.focus(); box.scrollIntoView({ block: "nearest" }); } else open.focus();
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
      say(options.place === "details" ? "Suggesting…" : "Writing…");
      try {
        let context = {};
        // A screen may need to read something first (a layer's fields), so its account may be a promise.
        try { context = (options.context && await options.context()) || {}; } catch { context = {}; }
        let answer;
        try {
          answer = await asstHelpApi("/content/assistant/help", {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify(asstHelpBody(options.place, ask.value, context)),
          });
        } catch (e) {
          // No status is no answer at all: the browser's own "Failed to fetch" is not for the reader.
          throw e && typeof e.status === "number" ? e : new Error("The assistant could not be reached. Try again.");
        }
        let said = null;
        if (options.apply) {
          before = typeof options.snapshot === "function" ? options.snapshot() : null;
          said = options.apply(answer);
        } else {
          before = field.value;
          field.value = answer.text || "";
          field.dispatchEvent(new Event("input", { bubbles: true }));
          field.dispatchEvent(new Event("change", { bubbles: true }));
          // The screen may know what the answer lost (the Inbox's ${username}), and says it beside the usual words.
          if (typeof options.check === "function") said = options.check(before, field.value) || null;
        }
        undo.hidden = before === null || (options.apply && typeof options.restore !== "function");
        const done = asstHelpDoneWords(options.place, answer);
        say(typeof said === "string" ? (options.apply ? said : `${said} ${done}`) : done);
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
      let said = null;
      if (options.apply) said = options.restore(before);
      else {
        field.value = before;
        field.dispatchEvent(new Event("input", { bubbles: true }));
        field.dispatchEvent(new Event("change", { bubbles: true }));
      }
      before = null;
      // The focus moves before Undo hides: a hidden button that holds it drops it on the page (ux review 2026-12-12).
      const next = typeof options.focusAfterUndo === "function" ? options.focusAfterUndo() : null;
      const target = next || (field.matches && field.matches("input, textarea, select") ? field : ask);
      target.focus();
      undo.hidden = true;
      say(typeof said === "string" ? said : "Put back as it was.");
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
    // The fields by the names on the screen, joined as the reader's language joins them.
    const words = { title: "Title", snippet: "Summary", description: "Description", tags: "Tags" };
    const word = k => asstHelpT(words[k] || k);
    const list = names => {
      try { return new Intl.ListFormat(document.documentElement.lang || undefined, { type: "conjunction" }).format(names); } catch { return names.join(", "); }
    };
    for (const [, el] of present) el.classList.add("assthelp-field");
    // What the assistant wrote in each field, so Undo puts back only the fields still holding it: what the person typed
    // after the suggestion is theirs (ux review 2026-12-12).
    let written = {};
    let restored = null;
    const unmark = el => el.classList.remove("assthelp-suggested");
    asstHelpAttach(options.after || present[0][1], {
      place: "details",
      context: options.context,
      after: options.after,
      snapshot: () => Object.fromEntries(present.map(([k, el]) => [k, el.value])),
      restore: kept => {
        const kept_ = [];
        let first = null;
        for (const [k, el] of present) {
          if (!(k in written)) continue;
          unmark(el);
          if (el.value !== written[k]) { kept_.push(word(k)); continue; }
          el.value = kept[k];
          el.dispatchEvent(new Event("input", { bubbles: true }));
          first = first || el;
        }
        written = {};
        restored = first;
        return kept_.length ? asstHelpT("Put back as it was, except what you changed after the suggestion: {0}.", list(kept_)) : "Put back as it was.";
      },
      focusAfterUndo: () => restored,
      apply: answer => {
        const got = asstHelpDetails(answer);
        const filled = [];
        written = {};
        for (const [k, el] of present) {
          if (got[k] === undefined) continue;
          el.value = el.maxLength > 0 ? got[k].slice(0, el.maxLength) : got[k];
          el.dispatchEvent(new Event("input", { bubbles: true }));
          written[k] = el.value;
          // Marked until the person writes in it, so a field changed out of view is found when it is scrolled to.
          el.classList.add("assthelp-suggested");
          el.addEventListener("input", () => unmark(el), { once: true });
          filled.push(word(k));
        }
        if (!filled.length) throw new Error("The assistant suggested nothing these fields take. Try again.");
        return asstHelpT("Suggested: {0}. Each is outlined. Check them before you save; Undo puts them back.", list(filled));
      },
    });
  }

  root.asstHelpT = asstHelpT;
  root.asstHelpAttach = asstHelpAttach;
  root.asstHelpDetailsAttach = asstHelpDetailsAttach;
  root.asstHelpQuestions = asstHelpQuestions;
  root.asstHelpForget = asstHelpForget;
})(typeof globalThis !== "undefined" ? globalThis : this);
