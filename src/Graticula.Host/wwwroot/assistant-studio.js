/*
  Studio's assistant — ADR-346. A panel at the side of every Studio screen where a member describes what they need and
  the assistant does it with their own rights, through the same tools an MCP client has (ADR-341, ADR-345). The
  conversation runs on the server with the organization's key; this file draws it and keeps it for the tab's session.

  Its own file, and every name in it starts with `asst`: Studio's classic scripts share one namespace. The panel is not
  modal: a person asks for a form and wants to see the form appear behind it. A change the assistant wants to make waits
  for Approve or Decline while the user has chosen to be asked (the default, ADR-346 §5.9 (a)); the choice is kept in
  this browser. Text from the model is drawn as text, never as HTML, and only http(s) addresses become links.
*/
(function (root) {
  "use strict";

  /** Where the conversation is kept for the tab's session; removed at sign-out. */
  const ASST_KEY = "gis-assistant";
  /** Where the user's choice of mode is kept in this browser. */
  const ASST_MODE_KEY = "gis-assistant-mode";
  /** What the server tells the model when a change is declined (AssistantLoop.Declined). */
  const ASST_DECLINED = "The user declined this change. It was not made.";

  /** A tool's name as a person reads it: search_items → search items, a toolbox's tool → toolbox › tool. */
  const asstToolWords = name => String(name || "").replace(/__/g, " › ").replace(/_/g, " ");

  /** A provider's name as the panel says it. */
  const asstProviderWords = provider =>
    provider === "anthropic" ? "Claude (Anthropic)" : provider === "openai" ? "OpenAI" : String(provider || "");

  /** One argument's value, short: a string as it is, anything else as JSON, both cut at 160 characters. */
  function asstValueWords(value) {
    if (value === null || value === undefined) return "—";
    const text = typeof value === "string" ? value : JSON.stringify(value);
    return text.length > 160 ? `${text.slice(0, 159)}…` : text;
  }

  /** The arguments of a waiting change as label and value pairs, at most twelve. */
  function asstInputLines(input) {
    if (!input || typeof input !== "object") return [];
    return Object.keys(input).slice(0, 12).map(key => [key.replace(/_/g, " "), asstValueWords(input[key])]);
  }

  /**
   * Text split into plain parts and links. Only http and https addresses are links, and the punctuation that ends a
   * sentence is not part of the address.
   */
  function asstLinkParts(text) {
    const parts = [];
    const source = String(text || "");
    const pattern = /https?:\/\/[^\s<>"']+/g;
    let at = 0;
    let match;
    while ((match = pattern.exec(source)) !== null) {
      let href = match[0];
      while (/[.,;:!?)\]]$/.test(href)) href = href.slice(0, -1);
      if (match.index > at) parts.push({ text: source.slice(at, match.index) });
      parts.push({ text: href, href });
      at = match.index + href.length;
      pattern.lastIndex = at;
    }
    if (at < source.length) parts.push({ text: source.slice(at) });
    return parts;
  }

  /**
   * What the log shows for a conversation: the person's messages, the model's words, and a line for each tool it used
   * or was declined. A tool entry's answers are read for the declined ones; their text is not shown.
   */
  function asstItems(conversation) {
    const items = [];
    const list = Array.isArray(conversation) ? conversation : [];
    for (let i = 0; i < list.length; i++) {
      const entry = list[i] || {};
      if (entry.role === "user") {
        items.push({ kind: "user", text: entry.text || "" });
      } else if (entry.role === "assistant") {
        if (entry.text) items.push({ kind: "model", text: entry.text });
        const next = list[i + 1];
        const answers = next && next.role === "tool" && Array.isArray(next.results) ? next.results : [];
        for (const call of Array.isArray(entry.calls) ? entry.calls : []) {
          const answer = answers.find(r => r && r.id === call.id);
          if (!answer) continue;
          const declined = answer.isError && answer.text === ASST_DECLINED;
          items.push({ kind: declined ? "declined" : answer.isError ? "failed" : "used", name: call.name, tool: asstToolWords(call.name) });
        }
      }
    }
    return items;
  }

  /** What a tool did, as a person says it; a tool not named here is "Used <its name>". */
  const ASST_DONE = {
    search_items: "Searched your content", get_item: "Read an item", describe_service: "Read a service's layers",
    query_features: "Queried features", list_services: "Listed services", create_form: "Made a form",
    create_web_map: "Made a web map", create_dashboard: "Made a dashboard", run_gp_task: "Ran a task",
  };

  /** What a change is called before it is made, for Declined and the pending card's title. */
  const ASST_CHANGE = { create_form: "Make a form", create_web_map: "Make a web map", create_dashboard: "Make a dashboard" };

  /** The words a used, declined or failed tool is shown with (ux review 2026-12-12: verbs, not tool names). */
  function asstStepWords(item) {
    const change = ASST_CHANGE[item.name] || item.tool;
    if (item.kind === "declined") return `You declined: ${change}`;
    if (item.kind === "failed") return `Tried: ${change}. It did not work.`;
    return ASST_DONE[item.name] || `Used ${item.tool}`;
  }

  const asstCount = (n, one, many) => `${n} ${n === 1 ? one : many}`;

  /**
   * One sentence that says what a waiting change will do, so it can be approved without reading its arguments
   * (ux review 2026-12-12). The arguments stay under Details.
   */
  function asstChangeSummary(change) {
    const input = (change && change.input) || {};
    const title = typeof input.title === "string" && input.title ? `“${input.title}”` : "";
    switch (change && change.name) {
      case "create_form": {
        const parts = [`A private form${title ? ` ${title}` : ""}`];
        if (input.service) parts.push(`writing to ${input.service}, layer ${Number.isInteger(input.layer) ? input.layer : 0}`);
        const questions = Array.isArray(input.questions) ? input.questions : null;
        if (questions && questions.length) {
          const names = questions.slice(0, 4).map(q => (q && (q.label || q.name)) || "?").join(", ");
          parts.push(`with ${asstCount(questions.length, "question", "questions")} (${names}${questions.length > 4 ? ", …" : ""})`);
        } else if (input.service && !input.model) {
          parts.push("with a question for each of the layer's fields");
        }
        return `${parts.join(", ")}.${input.publish ? " It will be published to the layer." : ""}`;
      }
      case "create_web_map": {
        const layers = Array.isArray(input.layers) ? input.layers : [];
        return `A private web map${title ? ` ${title}` : ""}${layers.length ? ` with ${asstCount(layers.length, "layer", "layers")}: ${layers.slice(0, 4).join(", ")}${layers.length > 4 ? ", …" : ""}` : ""}, on an OpenStreetMap basemap.`;
      }
      case "create_dashboard":
        return `A private dashboard${title ? ` ${title}` : ""}${input.document ? "" : ", empty"}.`;
      default:
        return "";
    }
  }

  /** What the status line says after a turn. */
  function asstStatusWords(status, pendingCount) {
    switch (status) {
      case "waiting":
        return pendingCount === 1 ? "A change is waiting for your answer." : `${pendingCount} changes are waiting for your answer.`;
      case "limit": return "The assistant stopped after many steps. Write “go on” to let it continue.";
      case "length": return "The answer was cut off at its length limit.";
      case "refused": return "The assistant declined to answer.";
      default: return "";
    }
  }

  /** Whether every waiting change has an answer, so the turn can go on. */
  const asstAllDecided = (pending, decisions) =>
    Array.isArray(pending) && pending.length > 0 && pending.every(p => Object.prototype.hasOwnProperty.call(decisions || {}, p.id));

  /** The body of a turn. */
  function asstTurnBody(state, message, decisions, confirm) {
    const body = { conversation: state.conversation || [], confirm: !!confirm };
    if (message) body.message = message;
    if (decisions) { body.decisions = decisions; body.partial = state.partial || []; }
    return body;
  }

  const pure = {
    asstToolWords, asstProviderWords, asstValueWords, asstInputLines, asstLinkParts, asstItems, asstStepWords, asstChangeSummary,
    asstStatusWords, asstAllDecided, asstTurnBody, ASST_DECLINED,
  };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  const $ = id => document.getElementById(id);
  let asstState = { conversation: [], pending: [], partial: [] };
  let asstDecisions = {};
  let asstBusy = false;
  let asstOpener = null;

  function asstRead() {
    try {
      const kept = JSON.parse(sessionStorage.getItem(ASST_KEY) || "null");
      if (kept && Array.isArray(kept.conversation)) {
        asstState = { conversation: kept.conversation, pending: kept.pending || [], partial: kept.partial || [] };
      }
    } catch { /* a conversation that does not parse is not kept */ }
  }

  function asstKeep() {
    try { sessionStorage.setItem(ASST_KEY, JSON.stringify(asstState)); } catch { /* full: the conversation still works */ }
  }

  const asstConfirming = () => !document.querySelector('input[name="asstMode"][value="direct"]')?.checked;

  /** A line in the live region, emptied first so the same sentence twice is said twice. */
  function asstSay(message, bad = false) {
    const line = $("asstStatus");
    if (!line) return;
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) setTimeout(() => { if ($("asstStatus") === line) line.textContent = message; }, 30);
  }

  function asstText(element, text) {
    for (const part of asstLinkParts(text)) {
      if (part.href) {
        const a = document.createElement("a");
        a.href = part.href;
        a.textContent = part.text;
        if (!part.href.startsWith(location.origin)) { a.target = "_blank"; a.rel = "noopener"; }
        element.append(a);
      } else {
        element.append(document.createTextNode(part.text));
      }
    }
  }

  function asstDraw(extraUserText) {
    const log = $("asstLog");
    if (!log) return;
    log.replaceChildren();
    const items = asstItems(asstState.conversation);
    if (extraUserText) items.push({ kind: "user", text: extraUserText });
    if (items.length === 0) {
      const empty = document.createElement("p");
      empty.className = "asstempty";
      empty.textContent = "Ask for something to be made or found — for example, “make a field form for the trees layer” or “a web map of the parcels and roads”.";
      log.append(empty);
    }
    for (const item of items) {
      const p = document.createElement("p");
      if (item.kind === "user" || item.kind === "model") {
        p.className = item.kind === "user" ? "asstmsg asstyou" : "asstmsg asstit";
        const who = document.createElement("span");
        who.className = "sr-only";
        who.textContent = item.kind === "user" ? "You: " : "Assistant: ";
        p.append(who);
        asstText(p, item.text);
      } else {
        p.className = `asststep asst-${item.kind}`;
        p.textContent = asstStepWords(item);
      }
      log.append(p);
    }
    log.scrollTop = log.scrollHeight;
    asstDrawPending();
  }

  function asstDrawPending() {
    const box = $("asstPending");
    if (!box) return;
    box.replaceChildren();
    const pending = asstState.pending || [];
    box.hidden = pending.length === 0;
    if (pending.length === 0) return;
    const head = document.createElement("h3");
    head.id = "asstPendingHead";
    head.textContent = pending.length === 1 ? "Make this change?" : "Make these changes?";
    box.append(head);
    for (const change of pending) {
      const card = document.createElement("div");
      card.className = "asstchange";
      const title = document.createElement("p");
      title.className = "asstchangetitle";
      title.textContent = ASST_CHANGE[change.name] || change.title || asstToolWords(change.name);
      card.append(title);
      const summary = asstChangeSummary(change);
      if (summary) {
        const said = document.createElement("p");
        said.className = "asstchangesays";
        said.textContent = summary;
        card.append(said);
      }
      const lines = asstInputLines(change.input);
      if (lines.length) {
        const more = document.createElement("details");
        const label = document.createElement("summary");
        label.textContent = "Details";
        more.append(label);
        const dl = document.createElement("dl");
        for (const [label, value] of lines) {
          const dt = document.createElement("dt");
          dt.textContent = label;
          const dd = document.createElement("dd");
          dd.textContent = value;
          dl.append(dt, dd);
        }
        more.append(dl);
        card.append(more);
      }
      const row = document.createElement("div");
      row.className = "asstchoices";
      const decided = asstDecisions[change.id];
      for (const [make, words] of [[true, "Approve"], [false, "Decline"]]) {
        const button = document.createElement("button");
        button.type = "button";
        button.textContent = words;
        button.className = make ? "primary" : "";
        button.dataset.asstDecide = change.id;
        button.dataset.asstMake = String(make);
        button.setAttribute("aria-pressed", String(decided === make));
        button.setAttribute("aria-label", `${words}: ${title.textContent}`);
        row.append(button);
      }
      card.append(row);
      box.append(card);
    }
  }

  async function asstTurn(message, decisions) {
    if (asstBusy) return;
    asstBusy = true;
    $("asstPanel")?.setAttribute("aria-busy", "true");
    $("asstSend")?.setAttribute("aria-disabled", "true");
    if (message) asstDraw(message);
    asstSay("Working…");
    try {
      const answer = await root.api("/content/assistant/turn", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(asstTurnBody(asstState, message, decisions, asstConfirming())),
      });
      asstState = { conversation: answer.conversation || [], pending: answer.pending || [], partial: answer.partial || [] };
      asstDecisions = {};
      asstKeep();
      asstDraw();
      asstSay(asstStatusWords(answer.status, asstState.pending.length));
      if (asstState.pending.length) {
        document.querySelector("#asstPending button[data-asst-decide]")?.focus();
      } else if (decisions) {
        // The card that held the focus is gone; the message box is where the conversation goes on.
        $("asstInput")?.focus();
      }
    } catch (e) {
      asstDraw();
      if (message && $("asstInput") && !$("asstInput").value) $("asstInput").value = message;
      const own = e && Array.isArray(e.details) && e.details.length ? ` (${e.details[0]})` : "";
      asstSay(e && e.message ? e.message + own : "The assistant could not be reached. Try again.", true);
      // The redraw replaced the button that had the focus (ux re-check 2026-12-12): give it back to the decision, or to
      // the message box.
      const back = document.querySelector('#asstPending button[aria-pressed="true"]')
        || document.querySelector("#asstPending button[data-asst-decide]");
      (back || $("asstInput"))?.focus();
    } finally {
      asstBusy = false;
      $("asstPanel")?.removeAttribute("aria-busy");
      $("asstSend")?.removeAttribute("aria-disabled");
    }
  }

  function asstOpen(opener) {
    const panel = $("asstPanel");
    if (!panel) return;
    asstOpener = opener || null;
    panel.hidden = false;
    document.documentElement.dataset.assistant = "open";
    for (const id of ["asstOpen", "barAssistant"]) $(id)?.setAttribute("aria-expanded", "true");
    asstDraw();
    $("asstInput")?.focus();
  }

  function asstClose() {
    const panel = $("asstPanel");
    if (!panel || panel.hidden) return;
    panel.hidden = true;
    delete document.documentElement.dataset.assistant;
    for (const id of ["asstOpen", "barAssistant"]) $(id)?.setAttribute("aria-expanded", "false");
    (asstOpener && asstOpener.isConnected && !asstOpener.closest("[hidden]") ? asstOpener : $("asstOpen"))?.focus();
  }

  /** Asks the server whether this member has an assistant, and shows or hides the two buttons that open it. */
  async function asstLoad() {
    let answer = null;
    try { answer = await root.api("/content/assistant"); } catch { answer = null; }
    const available = !!(answer && answer.available);
    for (const id of ["asstOpen", "barAssistant"]) { const b = $(id); if (b) b.hidden = !available; }
    if (!available) { asstClose(); if ($("asstPanel")) $("asstPanel").hidden = true; return; }
    const provider = asstProviderWords(answer.provider);
    if ($("asstWho")) $("asstWho").textContent = answer.model ? `${provider} · ${answer.model}` : provider;
    if ($("asstNote")) {
      $("asstNote").textContent = `What you write, and what the assistant reads to answer you, is sent to ${provider} under your organization's account. It can do only what you can do.`;
    }
    let mode = "confirm";
    try { mode = localStorage.getItem(ASST_MODE_KEY) === "direct" ? "direct" : "confirm"; } catch { /* storage refused */ }
    const radio = document.querySelector(`input[name="asstMode"][value="${mode}"]`);
    if (radio) radio.checked = true;
    asstRead();
  }

  document.addEventListener("click", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (!target) return;
    const opener = target.closest("#asstOpen, #barAssistant");
    if (opener) {
      if ($("asstPanel")?.hidden) asstOpen(opener); else asstClose();
      return;
    }
    if (target.closest("#asstClose")) { asstClose(); return; }
    if (target.closest("#asstNew")) {
      if (asstBusy) return;
      asstState = { conversation: [], pending: [], partial: [] };
      asstDecisions = {};
      asstKeep();
      asstDraw();
      asstSay("A new conversation.");
      $("asstInput")?.focus();
      return;
    }
    const decide = target.closest("button[data-asst-decide]");
    if (decide && !asstBusy) {
      asstDecisions[decide.dataset.asstDecide] = decide.dataset.asstMake === "true";
      if (asstAllDecided(asstState.pending, asstDecisions)) {
        asstTurn(null, { ...asstDecisions });
      } else {
        asstDrawPending();
        document.querySelector(`#asstPending button[data-asst-decide]:not([aria-pressed="true"])`)?.focus();
      }
    }
  });

  document.addEventListener("submit", event => {
    if (!(event.target instanceof Element) || event.target.id !== "asstForm") return;
    event.preventDefault();
    if (asstBusy) return;
    const input = $("asstInput");
    const text = (input?.value || "").trim();
    if (!text) { asstSay("Write a message first.", true); input?.focus(); return; }
    if ((asstState.pending || []).length) { asstSay("Answer the waiting change first.", true); return; }
    input.value = "";
    asstTurn(text, null);
  });

  document.addEventListener("keydown", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (event.key === "Enter" && !event.shiftKey && !event.isComposing && target && target.id === "asstInput") {
      event.preventDefault();
      $("asstForm")?.requestSubmit();
    } else if (event.key === "Escape" && target && target.closest("#asstPanel")) {
      asstClose();
    }
  });

  document.addEventListener("change", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (target && target.matches('input[name="asstMode"]')) {
      try { localStorage.setItem(ASST_MODE_KEY, target.value === "direct" ? "direct" : "confirm"); } catch { /* storage refused */ }
    }
  });

  root.asstLoad = asstLoad;
})(typeof globalThis !== "undefined" ? globalThis : this);
