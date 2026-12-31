/*
  Organization › Settings › AI assistants › Assistant in Studio — ADR-346 §5.3, ADR-348 §3. The administrator adds connections (an
  Anthropic or OpenAI key, or an OpenAI-compatible server's address) and chooses which one each place uses: Studio's
  conversation, Map Viewer's, and the form, Arcade, filter and item-details helpers. A place with no connection has no
  assistant. The setting is the one GET/PUT /admin/settings/assistant stores, sent whole. A key is write-only: the server
  keeps it sealed and says only that one is set and how it ends, so the key field is always empty and an empty field
  keeps the key.

  Its own file, and every name in it starts with `asstSet`: Studio's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  const asstSetProviderWords = provider =>
    provider === "anthropic" ? "Anthropic (Claude)"
      : provider === "openai" ? "OpenAI"
        : provider === "compatible" ? "OpenAI-compatible server" : "None";

  /** Each place, in the order the server lists them, with what it is and where it is. */
  const ASST_SET_PLACES = {
    chat: { label: "Studio conversation", hint: "The Assistant panel in Studio: makes forms, maps and dashboards, answers about content.", conversation: true },
    map: { label: "Map Viewer conversation", hint: "The Assistant panel in Map Viewer: sees the map, its layers and what you mark, and runs analysis.", conversation: true },
    form: { label: "Form helper", hint: "Writes questions in the form designer.", conversation: false },
    arcade: { label: "Arcade helper", hint: "Writes an expression beside pop-up, label and style expression fields.", conversation: false },
    filter: { label: "Filter helper", hint: "Writes a filter (a where clause) beside filter fields.", conversation: false },
    details: { label: "Item details helper", hint: "Suggests a title, summary, description and tags on an item's page.", conversation: false },
  };

  const asstSetPlaceWords = place => ASST_SET_PLACES[place] || { label: place, hint: "", conversation: false };

  /** Where a provider's key is made, for the hint under the field. */
  const asstSetKeyHome = provider =>
    provider === "openai" ? "platform.openai.com" : "platform.claude.com";

  /**
   * The provider's own page for making a key, and the three steps to it (owner, 2026-12-12: make getting a key easy).
   * A key cannot be fetched for the administrator: neither provider gives one for a username and password, and asking
   * for another site's password is what a phishing page does. Read 2026-12-12: console.anthropic.com/settings/keys
   * answers 301 to platform.claude.com/settings/keys; OpenAI's quickstart links platform.openai.com/api-keys.
   */
  const ASST_SET_KEY_PAGES = {
    anthropic: { url: "https://platform.claude.com/settings/keys", site: "Claude Console", a: "a", not: "claude.ai" },
    openai: { url: "https://platform.openai.com/api-keys", site: "OpenAI Platform", a: "an", not: "ChatGPT" },
  };

  function asstSetKeySteps(provider) {
    const page = ASST_SET_KEY_PAGES[provider];
    if (!page) return null;
    return {
      url: page.url,
      link: asstSetT("Open the {0}'s API keys page", page.site),
      steps: [
        `Sign in there. It is ${page.a} ${page.site} account, not your ${page.not} one; you can make one with the same email.`,
        "Create a key and copy it. It is shown only once.",
        "Paste it below and press Keep this connection. The key is tried at once.",
      ],
    };
  }

  /** The hint under the key field, for the connection being edited. */
  function asstSetKeyWords(connection, provider, endpoint) {
    const same = connection && connection.provider === provider && (provider !== "compatible" || connection.endpoint === endpoint);
    if (same && connection.keySet) {
      return connection.keyEnds
        ? `A key is set, ending in ${connection.keyEnds}. Leave this empty to keep it, or paste a new one to replace it.`
        : "A key is set. Leave this empty to keep it, or paste a new one to replace it.";
    }
    if (provider === "compatible") return "Optional: the key your server asks for. Ollama asks for none.";
    return `Paste an API key from ${asstSetKeyHome(provider)}. A Claude or ChatGPT subscription is not an API key: API use is billed separately, to the account the key belongs to.`;
  }

  /**
   * What a refused try says beside its field (seen 2026-12-12: the provider's own text, with its request id, and the
   * SDK's retries strung together). A 400 is this server's own sentence and is said as it is.
   */
  function asstSetRefusedWords(provider, endpoint, refused) {
    const status = refused && refused.status;
    const own = String((refused && refused.message) || "").replace(/\s*\(request_id:[^)]*\)/g, "").trim();
    if (status === 400) return own || "The server refused this connection.";
    const said = refused && refused.body && refused.body.error ? refused.body.error.providerStatus : null;
    if (said === 401 || said === 403) {
      return provider === "compatible"
        ? "The server refused the key. Check the key it asks for, or leave the field empty if it asks for none."
        : "The provider refused this key. Check that it was copied whole and has not been deleted.";
    }
    if (said === 404 && provider === "compatible") {
      return "The server answered, but not as an OpenAI-compatible server. Check that the address ends in its version, such as /v1.";
    }
    if (said == null || said === 0) {
      return provider === "compatible"
        ? asstSetNothingAnswered(asstSetHost(endpoint))
        : "The provider could not be reached. Try again in a moment.";
    }
    return own ? asstSetT("Refused: {0}", own) : "The provider refused.";
  }

  const asstSetNothingAnswered = host => (host
    ? asstSetT("Nothing answered at {0}. Check the address and that the server is running.", host)
    : asstSetT("Nothing answered at that address. Check the address and that the server is running."));

  /** What a try that failed says: the refusal in words, or that this server was not reached (no status at all). */
  function asstSetTryWords(connection, refused) {
    return refused && typeof refused.status === "number"
      ? asstSetInLanguage(asstSetRefusedWords(connection.provider, connection.endpoint, refused))
      : asstSetT("This server could not be reached. Try again.");
  }

  /**
   * The form while a connection is tried (ux review 2026-12-12): Keep says Trying and looks it, and the fields hold still,
   * so the answer cannot be about an address the field no longer shows. Cancel stays open.
   */
  function asstSetTrying(on) {
    const done = $("asstSetConnDone");
    if (done) {
      if (on) { done.setAttribute("aria-disabled", "true"); done.textContent = "Trying…"; }
      else { done.removeAttribute("aria-disabled"); done.textContent = "Keep this connection"; }
    }
    for (const id of ["asstSetConnName", "asstSetEndpoint", "asstSetKey"]) {
      const input = $(id);
      if (input) input.readOnly = on;
    }
    const provider = $("asstSetProvider");
    if (provider) provider.disabled = on;
  }

  /** What Keep says: whether the connection was tried and what it offers. */
  function asstSetKeptWords(name, models) {
    if (!models) return `${name} is in the list. Save to keep it.`;
    const n = models.length;
    return n === 0
      ? `${name} works, but lists no models: type the model's name in each place. Save to keep it.`
      : `${name} works: ${n === 1 ? "1 model" : `${n} models`} to choose from. Save to keep it.`;
  }

  /** What is sent where, said before a connection is kept (ADR-348 §6, the transparency note). */
  function asstSetOutWords(provider, endpoint) {
    // Three whole sentences, with only a name in the slot (ux review 2026-12-27: a clause joined in stayed English, and
    // Arabic read "sent to no organizations").
    if (provider !== "compatible") {
      return asstSetT("What a member writes, what is on their screen, and the content the assistant reads to answer — names, fields and rows of the layers it queries — are sent to {0}, under your organization's account, and billed there. Nothing is kept on this server after the conversation ends except the audit log of what was done.",
        asstSetT(asstSetProviderWords(provider)));
    }
    const host = asstSetHost(endpoint);
    return host
      ? asstSetT("What a member writes, what is on their screen, and the content the assistant reads to answer — names, fields and rows of the layers it queries — are sent to the server at {0}. Nothing is kept on this server after the conversation ends except the audit log of what was done.", host)
      : asstSetT("What a member writes, what is on their screen, and the content the assistant reads to answer — names, fields and rows of the layers it queries — are sent to the server at the address above. Nothing is kept on this server after the conversation ends except the audit log of what was done.");
  }

  function asstSetHost(endpoint) {
    try { return new URL(endpoint).host; } catch { return ""; }
  }

  /** A sentence with its values, in the reader's language; as written without i18n.js. A sentence is put in the reader's
      language here, before its values are in it, because the page's own translation has only the joined text to go by. */
  const asstSetT = (key, ...values) => (typeof GraticulaI18n !== "undefined" && GraticulaI18n.t ? GraticulaI18n.t(key, ...values)
    : String(key).replace(/\{(\d+)\}/g, (m, i) => values[Number(i)] ?? m));
  /** One of the page's words in the reader's language, to be a value in a sentence: a capitalised value is left as
      written by the page's translation (ADR-349 §5). */
  const asstSetInLanguage = word => asstSetT(word);

  /** One connection as its list row says it. */
  function asstSetConnectionLine(connection) {
    const what = asstSetInLanguage(asstSetProviderWords(connection.provider));
    if (connection.provider === "compatible") {
      const host = asstSetHost(connection.endpoint);
      // Each form a whole sentence: "{0} at {1}{2}" had only "at" for words, which no catalog takes, and stayed English
      // in every language (ADR-349 review, 2026-12-14).
      if (!host) return `${what}, no address set`;
      return connection.keySet ? `${what} at the address ${host}, with a key` : `${what} at the address ${host}`;
    }
    if (connection.newKey) return `${what}, new key to be checked when you save`;
    if (!connection.keySet) return `${what}, no key set`;
    return `${what}, key ending in ${connection.keyEnds || "…"}`;
  }

  /** Where a connection sends what members write, said on its row at rest (ux review 2026-12-12), not only while editing. */
  function asstSetSendsWords(connection) {
    if (connection.provider === "compatible") return `Sends to ${asstSetHost(connection.endpoint) || "an address not set"}`;
    return `Sends to ${connection.provider === "openai" ? "OpenAI" : "Anthropic"}, billed to the key's account`;
  }

  /** The model hint under a place: what it uses, or what to do to choose. */
  function asstSetModelHintWords(connection, model, fallback) {
    if (!connection) return "Off here.";
    if (model) return `Uses ${model}.`;
    return fallback ? `Leave empty for ${fallback}, or choose another.` : "Choose a model: List models shows what this connection offers.";
  }

  /** What Remove says: the connection, and the places now off because they used it. */
  function asstSetRemovedWords(name, places) {
    const labels = places.map(p => asstSetInLanguage(asstSetPlaceWords(p).label));
    if (!labels.length) return asstSetT("{0} was removed from the list. Save to keep this.", name);
    if (labels.length === 1) return asstSetT("{0} was removed from the list; {1} is now off. Save to keep this, or Undo.", name, labels[0]);
    if (labels.length === 2) return asstSetT("{0} was removed from the list; {1} and {2} are now off. Save to keep this, or Undo.", name, labels[0], labels[1]);
    return asstSetT("{0} was removed from the list; {1}, {2} and {3} more are now off. Save to keep this, or Undo.",
      name, labels[0], labels[1], labels.length - 2);
  }

  /** A fresh id that no connection in the draft has. */
  function asstSetNewId(taken, random = Math.random) {
    // A few random tries, then a counter: a random source that repeats must not loop for ever.
    for (let i = 0; i < 8; i++) {
      const id = "c" + Math.floor(random() * 0xffffffff).toString(36);
      if (!taken.includes(id)) return id;
    }
    for (let n = taken.length + 1; ; n++) if (!taken.includes(`c${n}`)) return `c${n}`;
  }

  /** Whether a connection being edited can be kept, or the field that says why not. */
  function asstSetCheckConnection(form, before) {
    const name = String(form.name || "").trim();
    if (!name) return { problem: "Give the connection a name, such as Claude or Our Ollama.", field: "name" };
    if (name.length > 60) return { problem: "A name is at most 60 characters.", field: "name" };
    const provider = form.provider;
    const endpoint = String(form.endpoint || "").trim().replace(/\/+$/, "");
    const key = String(form.key || "").trim();
    if (provider === "compatible") {
      if (!/^https?:\/\/[^\s/]+/i.test(endpoint)) return { problem: "Enter the server's address, starting with https:// or http://.", field: "endpoint" };
    } else {
      const kept = before && before.provider === provider && before.keySet;
      if (!key && !kept) return { problem: "Enter the API key.", field: "key" };
    }
    const keepsKey = before && before.provider === provider && (provider !== "compatible" || before.endpoint === endpoint);
    return {
      connection: {
        id: before ? before.id : null,
        name,
        provider,
        endpoint: provider === "compatible" ? endpoint : null,
        keySet: !!(keepsKey && before.keySet),
        keyEnds: keepsKey ? before.keyEnds : null,
        newKey: key || null,
      },
    };
  }

  /** The most a monthly budget may be, as the server keeps it (AssistantSettings.MostMonthlyTokens). */
  const ASST_SET_MOST_TOKENS = 10000000000;

  /** A whole number with thousands separators, the same wherever the browser's language is. */
  const asstSetNumber = n => Number(n || 0).toLocaleString("en-US");

  /**
   * A budget field as the administrator wrote it: empty is no limit; otherwise a whole number of 1 to the most. Spaces and
   * commas as thousands separators are accepted; a fraction, a sign or a unit is not.
   */
  function asstSetBudgetRead(text, label) {
    const raw = String(text ?? "").trim();
    if (!raw) return { tokens: null };
    const digits = raw.replace(/[\s,_]/g, "");
    if (!/^\d+$/.test(digits)) return { problem: asstSetT("{0} is a whole number of tokens, such as 5000000, or empty for no limit.", label) };
    const tokens = Number(digits);
    if (tokens < 1) return { problem: asstSetT("{0} is at least 1 token, or empty for no limit.", label) };
    if (tokens > ASST_SET_MOST_TOKENS) return { problem: asstSetT("{0} is at most {1} tokens.", label, asstSetNumber(ASST_SET_MOST_TOKENS)) };
    return { tokens };
  }

  /**
   * A budget field read back under it, so 10000000 is seen to be ten million and not one (the owner typed 5 meaning
   * dollars, then 10000000, on 2026-12-13). Empty says there is no limit; a field that is not a number says nothing,
   * since the error line will.
   */
  function asstSetBudgetSays(text) {
    const read = asstSetBudgetRead(text, "");
    if (read.problem) return "";
    if (read.tokens === null) return "No limit.";
    const n = read.tokens;
    const round = v => asstSetNumber(Math.round(v * 10) / 10);
    if (n >= 1e9) return asstSetT("{0} tokens ({1} billion).", asstSetNumber(n), round(n / 1e9));
    if (n >= 1e6) return asstSetT("{0} tokens ({1} million).", asstSetNumber(n), round(n / 1e6));
    if (n >= 1e3) return asstSetT("{0} tokens ({1} thousand).", asstSetNumber(n), round(n / 1e3));
    return asstSetT("{0} tokens a month.", asstSetNumber(n));
  }

  /** The month the usage screen opens on, YYYY-MM in UTC, which is the month the server counts in. */
  function asstSetUsageMonthNow(now = new Date()) {
    return `${now.getUTCFullYear()}-${String(now.getUTCMonth() + 1).padStart(2, "0")}`;
  }

  /** The line above the usage tables, and the bar's fill (null when the organization has no limit). */
  function asstSetUsageSummary(answer) {
    if (!answer || !answer.organization) return { text: "", percent: null };
    const total = answer.organization;
    const limit = answer.monthlyTokens;
    const used = asstSetNumber(total.tokens);
    // Whole sentences, one after another: a month or a count joined in stayed English (ux review 2026-12-27). The
    // percentage is said, so that no colour has to carry it.
    const says = [];
    if (!total.calls) {
      says.push(answer.current ? asstSetT("Nothing was used this month.") : asstSetT("Nothing was used in {0}.", answer.month));
    } else {
      if (limit) {
        const of = asstSetNumber(limit), percent = Math.floor((total.tokens / limit) * 100);
        says.push(answer.current ? asstSetT("The organization used {0} of {1} tokens ({2}%) this month.", used, of, percent)
          : asstSetT("The organization used {0} of {1} tokens ({2}%) in {3}.", used, of, percent, answer.month));
      } else {
        says.push(answer.current ? asstSetT("The organization used {0} tokens this month.", used)
          : asstSetT("The organization used {0} tokens in {1}.", used, answer.month));
      }
      says.push(asstSetT("Calls: {0}.", asstSetNumber(total.calls)));
      if (!limit) says.push(asstSetT("No organization limit is set."));
      else if (total.tokens >= limit) says.push(asstSetT("The limit is reached."));
    }
    if (answer.memberMonthlyTokens) says.push(asstSetT("Each member may use {0} tokens a month.", asstSetNumber(answer.memberMonthlyTokens)));
    return { text: says.join(" "), percent: limit ? Math.min(100, Math.floor((total.tokens / limit) * 100)) : null };
  }

  /** One usage line as a table row's three cells. */
  function asstSetUsageRow(line, withProvider = false) {
    const name = withProvider && line.provider ? `${line.name} (${asstSetInLanguage(asstSetProviderWords(line.provider))})` : (line.name || "");
    return [name, asstSetNumber(line.tokens), asstSetNumber(line.calls)];
  }

  /** What Save would send, or the first place that says why it cannot be sent yet. */
  function asstSetCheck(draft, defaultModels) {
    const uses = {};
    const organisation = asstSetBudgetRead(draft.budgetOrg, asstSetInLanguage("The organization's budget"));
    if (organisation.problem) return { problem: organisation.problem, budget: "org" };
    const member = asstSetBudgetRead(draft.budgetMember, asstSetInLanguage("The member budget"));
    if (member.problem) return { problem: member.problem, budget: "member" };
    for (const [place, use] of Object.entries(draft.uses || {})) {
      if (!use || !use.connection) continue;
      const connection = (draft.connections || []).find(c => c.id === use.connection);
      if (!connection) return { problem: asstSetT("{0} uses a connection that was removed. Choose another.", asstSetInLanguage(asstSetPlaceWords(place).label)), place };
      const model = String(use.model || "").trim();
      if (/\s/.test(model)) return { problem: "A model name has no spaces.", place };
      if (!model && !(defaultModels || {})[connection.provider]) {
        return { problem: asstSetT("Choose a model for {0}: {1} has no default. List models shows what it offers.",
          asstSetInLanguage(asstSetPlaceWords(place).label), connection.name), place };
      }
      uses[place] = { connection: use.connection, model: model || null };
    }
    return {
      body: {
        connections: (draft.connections || []).map(c => {
          const sent = { id: c.id, name: c.name, provider: c.provider };
          if (c.provider === "compatible") sent.endpoint = c.endpoint;
          if (c.newKey) sent.key = c.newKey;
          return sent;
        }),
        uses,
        admin: !!draft.admin,
        monthlyTokens: organisation.tokens,
        memberMonthlyTokens: member.tokens,
      },
    };
  }

  /** The state line: which places are on, with what. */
  function asstSetStateWords(answer) {
    if (!answer) return "Off.";
    const names = Object.fromEntries((answer.connections || []).map(c => [c.id, c.name]));
    const on = (answer.places || Object.keys(ASST_SET_PLACES))
      .filter(p => answer.uses && answer.uses[p] && answer.uses[p].on)
      // The place is the page's own word and goes in translated; the connection and the model are names and do not
      // (ADR-349 §5: a capitalised value is left as written, so the label is translated before it is joined in).
      .map(p => `${asstSetInLanguage(asstSetPlaceWords(p).label)} (${names[answer.uses[p].connection]}, ${answer.uses[p].modelInUse})`);
    if (on.length === 0) {
      return (answer.connections || []).length === 0
        ? "Off. Members do not see an assistant anywhere."
        : "No place uses a connection yet, so members do not see an assistant anywhere.";
    }
    const where = on.length === 1 ? asstSetT("On in 1 place: {0}.", on[0]) : asstSetT("On in {0} places: {1}.", on.length, on.join("; "));
    return answer.admin ? `${where} ${asstSetT("Conversations may use administration tools.")}` : where;
  }

  const pure = {
    asstSetProviderWords, asstSetPlaceWords, asstSetKeyHome, asstSetKeySteps, asstSetKeptWords, asstSetRefusedWords, asstSetKeyWords, asstSetOutWords, asstSetConnectionLine,
    asstSetNewId, asstSetCheckConnection, asstSetCheck, asstSetStateWords, asstSetSendsWords, asstSetModelHintWords, asstSetRemovedWords,
    asstSetBudgetRead, asstSetBudgetSays, asstSetUsageMonthNow, asstSetUsageSummary, asstSetUsageRow, asstSetNumber,
  };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  const $ = id => document.getElementById(id);
  const h = text => String(text ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
  let asstSetLast = null;
  let asstSetDraft = null;
  let asstSetEditing = null;
  let asstSetBusy = false;
  /** What the server holds, as the draft says it, and whose screen it is: the draft differs from it while unsaved. */
  let asstSetSavedAs = null;
  let asstSetOwner = null;
  const asstSetModelLists = {};

  const asstSetTimers = {};
  /** A line in a live region, emptied first so the same sentence twice is said twice; a later one replaces an earlier.
      seen: the line answers a press, so it is brought into view too, once it is in the reader's language. */
  function asstSetSayIn(id, message, bad, seen = false) {
    const line = $(id);
    if (!line) return;
    clearTimeout(asstSetTimers[id]);
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) asstSetTimers[id] = setTimeout(() => {
      if ($(id) !== line) return;
      line.textContent = message;
      if (seen) requestAnimationFrame(() => line.scrollIntoView({ block: "nearest" }));
    }, 30);
  }
  /** Save's line, beside Save. */
  const asstSetSay = (message, bad = false) => asstSetSayIn("asstSetSays", message, bad);
  /** The connections' line, under the connection form or the list (ux review 2026-12-12: where the focus is). */
  function asstSetConnSay(message, bad = false, undo = false) {
    asstSetSayIn("asstSetConnSays", message, bad, true);
    const button = $("asstSetUndoRemove");
    if (button) button.hidden = !undo;
    if (!undo) asstSetRemoved = null;
  }
  /** What Remove took, for its Undo. */
  let asstSetRemoved = null;

  /** A field's own error, under it and named by it (ux review 2026-12-12); empty clears it. */
  function asstSetFieldError(field, message) {
    const ids = { name: ["asstSetConnName", "asstSetConnNameError"], key: ["asstSetKey", "asstSetKeyError"], endpoint: ["asstSetEndpoint", "asstSetEndpointError"] }[field];
    if (!ids) return;
    const input = $(ids[0]), line = $(ids[1]);
    if (!input || !line) return;
    line.textContent = message || "";
    line.hidden = !message;
    if (message) input.setAttribute("aria-invalid", "true"); else input.removeAttribute("aria-invalid");
  }

  /** The budget fields' shared error, under them and named by both (empty clears it). */
  function asstSetDrawBudgetSays() {
    for (const id of ["asstSetBudgetOrg", "asstSetBudgetMember"]) {
      const line = $(id + "Says");
      if (line && $(id)) line.textContent = asstSetBudgetSays($(id).value);
    }
  }

  function asstSetBudgetError(message, which) {
    const line = $("asstSetBudgetError");
    if (!line) return;
    line.textContent = message || "";
    line.hidden = !message;
    for (const [key, id] of [["org", "asstSetBudgetOrg"], ["member", "asstSetBudgetMember"]]) {
      const input = $(id);
      if (message && which === key) input.setAttribute("aria-invalid", "true"); else input.removeAttribute("aria-invalid");
    }
  }

  let asstSetUsageAsked = 0;

  /** Draws the month's usage: the organization's total against its budget, then members, places and models. */
  async function asstSetUsageLoad() {
    const month = $("asstSetUsageMonth");
    const total = $("asstSetUsageTotal");
    if (!month || !total) return;
    if (!month.value) month.value = asstSetUsageMonthNow();
    const mine = ++asstSetUsageAsked;
    let answer;
    try {
      answer = await root.api(`/admin/settings/assistant/usage?month=${encodeURIComponent(month.value)}`);
    } catch (e) {
      if (mine === asstSetUsageAsked) total.textContent = e && e.message ? `Usage could not be read: ${e.message}` : "Usage could not be read. Try again.";
      return;
    }
    if (mine !== asstSetUsageAsked || !answer) return;
    const summary = asstSetUsageSummary(answer);
    total.textContent = summary.text;
    const bar = $("asstSetUsageBar");
    bar.hidden = summary.percent === null;
    if (summary.percent !== null) bar.value = summary.percent;
    for (const [body, wrap, lines, withProvider] of [
      ["asstSetUsageMembers", "asstSetUsageMembersWrap", answer.members, false],
      ["asstSetUsagePlaces", "asstSetUsagePlacesWrap", answer.places, false],
      ["asstSetUsageModels", "asstSetUsageModelsWrap", answer.models, true],
    ]) {
      const rows = (lines || []).map(line => {
        const tr = document.createElement("tr");
        asstSetUsageRow(line, withProvider).forEach((text, i) => {
          const td = document.createElement("td");
          // On a phone the table is drawn as blocks and each cell says its column (table.rowblocks, ux review 2026-12-12).
          if (i > 0) { td.className = "num"; td.dataset.l = i === 1 ? "Tokens" : "Calls"; } else td.className = "lead";
          td.textContent = i === 0 && body === "asstSetUsagePlaces" ? asstSetPlaceWords(text).label : text;
          tr.append(td);
        });
        return tr;
      });
      $(body).replaceChildren(...rows);
      $(wrap).hidden = rows.length === 0;
    }
  }

  function asstSetDrawConnections() {
    const list = $("asstSetConns");
    const connections = asstSetDraft.connections;
    $("asstSetNoConns").hidden = connections.length > 0;
    list.innerHTML = connections.map(c => `
      <li class="asstset-connrow" data-id="${h(c.id)}">
        <span class="asstset-conntext"><strong translate="no">${h(c.name)}</strong><span class="hint">${h(asstSetConnectionLine(c))}</span>
          <span class="hint">${h(asstSetSendsWords(c))}</span></span>
        <span class="asstset-connactions">
          <button type="button" data-asst-edit="${h(c.id)}" aria-label="Edit ${h(c.name)}">Edit</button>
          <button type="button" data-asst-remove="${h(c.id)}" aria-label="Remove ${h(c.name)}">Remove</button>
        </span>
      </li>`).join("");
    $("asstSetAdd").hidden = connections.length >= 8 || asstSetEditing !== null;
    $("asstSetFull").hidden = connections.length < 8 || asstSetEditing !== null;
  }

  function asstSetDrawPlaces() {
    const places = (asstSetLast && asstSetLast.places) || Object.keys(ASST_SET_PLACES);
    const options = [`<option value="">None</option>`, ...asstSetDraft.connections.map(c => `<option value="${h(c.id)}" translate="no">${h(c.name)}</option>`)].join("");
    $("asstSetPlaces").innerHTML = places.map(place => {
      const words = asstSetPlaceWords(place);
      // One row a place where the card has room, a group named by the place (ux review 2026-12-12: six identical
      // "Connection" selects said nothing on their own, and six stacks ran to two screens on a phone).
      return `
        <div class="asstset-place" data-place="${h(place)}" role="group" aria-labelledby="asstSetPlace-${h(place)}">
          <div class="asstset-placetext"><span class="asstset-placename" id="asstSetPlace-${h(place)}">${h(words.label)}</span>
            <span class="hint" id="asstSetPlaceHint-${h(place)}">${h(words.hint)}</span></div>
          <div class="asstset-placeuse">
            <label class="asstset-sub" for="asstSetUse-${h(place)}">Connection</label>
            <select id="asstSetUse-${h(place)}" data-asst-use="${h(place)}" aria-describedby="asstSetPlaceHint-${h(place)}">${options}</select>
          </div>
          <div class="asstset-placemodel">
            <label class="asstset-sub" for="asstSetModel-${h(place)}">Model</label>
            <div class="copyrow">
              <input id="asstSetModel-${h(place)}" data-asst-model="${h(place)}" type="text" list="asstSetModels-${h(place)}"
                autocomplete="off" spellcheck="false" aria-describedby="asstSetModelHint-${h(place)} asstSetModelError-${h(place)}">
              <button type="button" data-asst-list="${h(place)}" aria-label="${h(asstSetT("List models for {0}", asstSetInLanguage(words.label)))}">List models</button>
            </div>
            <datalist id="asstSetModels-${h(place)}"></datalist>
            <p class="hint bad-inline asstset-error" id="asstSetModelError-${h(place)}" hidden></p>
            <p class="hint" id="asstSetModelHint-${h(place)}"></p>
            <p class="hint asstset-modelsays" id="asstSetModelSays-${h(place)}" role="status" aria-live="polite"></p>
          </div>
        </div>`;
    }).join("");
    for (const place of places) {
      const use = asstSetDraft.uses[place] || {};
      $(`asstSetUse-${place}`).value = use.connection && asstSetDraft.connections.some(c => c.id === use.connection) ? use.connection : "";
      $(`asstSetModel-${place}`).value = use.model || "";
      asstSetDrawPlace(place);
    }
  }

  /** One place's model row, for the connection chosen in it. */
  function asstSetDrawPlace(place) {
    const id = $(`asstSetUse-${place}`).value;
    const connection = asstSetDraft.connections.find(c => c.id === id);
    const row = document.querySelector(`.asstset-place[data-place="${place}"]`);
    row.classList.toggle("off", !connection);
    $(`asstSetModel-${place}`).disabled = !connection;
    const list = document.querySelector(`[data-asst-list="${place}"]`);
    if (list) list.disabled = !connection;
    const fallback = connection && asstSetLast && asstSetLast.defaultModels ? asstSetLast.defaultModels[connection.provider] : null;
    $(`asstSetModelHint-${place}`).textContent = asstSetModelHintWords(connection, $(`asstSetModel-${place}`).value.trim(), fallback);
    const listed = connection ? asstSetModelLists[connection.id] : null;
    $(`asstSetModels-${place}`).replaceChildren(...(listed || []).map(m => { const o = document.createElement("option"); o.value = m; return o; }));
  }

  function asstSetPlaceError(place, message) {
    const line = $(`asstSetModelError-${place}`);
    const input = $(`asstSetModel-${place}`);
    if (!line || !input) return;
    line.textContent = message || "";
    line.hidden = !message;
    if (message) input.setAttribute("aria-invalid", "true"); else input.removeAttribute("aria-invalid");
  }

  /** Reads every place's choice from the screen into the draft. */
  function asstSetReadPlaces() {
    for (const row of document.querySelectorAll(".asstset-place")) {
      const place = row.dataset.place;
      const connection = $(`asstSetUse-${place}`).value;
      asstSetDraft.uses[place] = connection ? { connection, model: $(`asstSetModel-${place}`).value.trim() || null } : null;
    }
    asstSetDraft.admin = $("asstSetAdmin").checked;
    asstSetDraft.budgetOrg = $("asstSetBudgetOrg").value;
    asstSetDraft.budgetMember = $("asstSetBudgetMember").value;
  }

  function asstSetShow(answer) {
    asstSetLast = answer;
    asstSetDraft = {
      connections: (answer.connections || []).map(c => ({ ...c, newKey: null })),
      uses: Object.fromEntries(Object.entries(answer.uses || {}).map(([p, u]) => [p, { connection: u.connection, model: u.model }])),
      admin: !!answer.admin,
      budgetOrg: answer.monthlyTokens == null ? "" : String(answer.monthlyTokens),
      budgetMember: answer.memberMonthlyTokens == null ? "" : String(answer.memberMonthlyTokens),
    };
    asstSetEditing = null;
    $("asstSetBudgetOrg").value = asstSetDraft.budgetOrg;
    $("asstSetBudgetMember").value = asstSetDraft.budgetMember;
    asstSetBudgetError("");
    asstSetDrawBudgetSays();
    $("asstSetConnForm").hidden = true;
    $("asstSetAdmin").checked = asstSetDraft.admin;
    $("asstSetState").textContent = asstSetStateWords(answer);
    asstSetDrawConnections();
    asstSetDrawPlaces();
    asstSetSavedAs = asstSetSnapshot();
    asstSetDrawDirty();
  }

  function asstSetSnapshot() {
    asstSetReadPlaces();
    // Only what Save sends: a connection kept as it was has other facts beside it than one just read, and is not a change.
    return JSON.stringify({
      ...asstSetDraft,
      connections: asstSetDraft.connections.map(c => [c.id, c.name, c.provider, c.endpoint || null, c.newKey || null]),
    });
  }

  /** Whether the connection form holds something its connection does not. */
  function asstSetFormDirty() {
    if (!asstSetEditing) return false;
    const before = asstSetEditing.id ? asstSetDraft.connections.find(c => c.id === asstSetEditing.id) : null;
    const provider = $("asstSetProvider").value;
    return $("asstSetConnName").value !== (before ? before.name : "")
      || provider !== (before ? before.provider : "anthropic")
      || (provider === "compatible" && $("asstSetEndpoint").value !== ((before && before.endpoint) || ""))
      || !!$("asstSetKey").value;
  }

  const asstSetDirty = () => !!asstSetDraft && asstSetSavedAs !== null && (asstSetFormDirty() || asstSetSnapshot() !== asstSetSavedAs);

  /** Discard is offered while there is something to discard. */
  function asstSetDrawDirty() {
    const dirty = asstSetDirty();
    $("asstSetDiscard").hidden = !dirty;
    if (!dirty) asstSetKept(false);
  }

  /** At the top of the card, under Now, which says what is saved: that what is below is not. */
  function asstSetKept(on) {
    asstSetSayIn("asstSetKeptSays", on ? "Your unsaved changes were kept. Save them, or discard them." : "");
    $("asstSetDiscardTop").hidden = !on;
  }

  /** The settings, or that they could not be read and a way to ask again. */
  function asstSetReadable(ok) {
    $("asstSetForm").hidden = !ok;
    $("asstSetNow").hidden = !ok;
    document.querySelector("#asstSetCard .asstset-usage").hidden = !ok;
    $("asstSetUnread").hidden = ok;
  }

  async function asstSetLoad(allowed) {
    const card = $("asstSetCard");
    if (!card) return;
    // Whose draft it is: another member signing in on the same page is not shown it, nor a key pasted into it.
    const owner = typeof signedInAs === "string" ? signedInAs : "";
    if (!allowed || (asstSetOwner !== null && asstSetOwner !== owner)) {
      if (asstSetEditing) asstSetCloseConnection(null, false);
      asstSetDraft = asstSetSavedAs = asstSetLast = null;
      card.hidden = true;
    }
    if (!allowed) return;
    asstSetOwner = owner;
    // Coming back to the screen with changes not saved: they are as they were left, and said to be (ux review 2026-12-27).
    if (asstSetDirty()) {
      card.hidden = false;
      asstSetDrawDirty();
      asstSetSay("");
      asstSetKept(true);
      asstSetUsageLoad();
      return;
    }
    card.hidden = true;
    let answer = null;
    try { answer = await root.api("/admin/settings/assistant"); } catch { /* said below */ }
    card.hidden = false;
    asstSetReadable(!!answer);
    if (!answer) return;
    asstSetShow(answer);
    asstSetSay("");
    asstSetUsageLoad();
  }

  /** Puts every setting back as the server holds it. */
  function asstSetDiscard(fromTop) {
    if (asstSetBusy) return;
    asstSetShow(asstSetLast);
    for (const place of Object.keys(asstSetDraft.uses)) asstSetPlaceError(place, "");
    asstSetConnSay("");
    $("asstSetKey").value = "";
    // Said where it was pressed.
    $(fromTop ? "asstSetAdd" : "asstSetSave").focus();
    asstSetSay(fromTop ? "" : "Changes discarded.");
    if (fromTop) asstSetSayIn("asstSetKeptSays", "Changes discarded.");
  }

  function asstSetDrawConnectionFields() {
    const provider = $("asstSetProvider").value;
    const before = asstSetEditing && asstSetEditing.id ? asstSetDraft.connections.find(c => c.id === asstSetEditing.id) : null;
    const endpoint = $("asstSetEndpoint").value.trim().replace(/\/+$/, "");
    $("asstSetEndpointRow").hidden = provider !== "compatible";
    $("asstSetKeyHint").textContent = asstSetKeyWords(before, provider, endpoint);
    $("asstSetOut").textContent = asstSetOutWords(provider, endpoint);
    // How to get a key: offered while there is none for this provider, not over a key already set.
    const steps = asstSetKeySteps(provider);
    const box = $("asstSetGetKey");
    if (box) {
      const hasKey = before && before.provider === provider && before.keySet;
      box.hidden = !steps || !!hasKey;
      if (steps && !hasKey) {
        const link = $("asstSetGetKeyLink");
        link.href = steps.url;
        link.textContent = `${steps.link} ${asstSetT("(opens in a new tab)")}`;
        const list = $("asstSetGetKeySteps");
        list.replaceChildren(...steps.steps.map(text => { const li = document.createElement("li"); li.textContent = text; return li; }));
      }
    }
  }

  function asstSetOpenConnection(id) {
    // What was typed in the open form is not thrown away by a press on another row (ux review 2026-12-27).
    if (asstSetEditing && (asstSetBusy || asstSetEditing.id === id || asstSetFormDirty())) {
      // Under Name, where the focus goes, and cleared as soon as it is written in.
      if (asstSetEditing.id !== id) asstSetFieldError("name", "Keep or cancel the connection you are editing first.");
      $("asstSetConnName").focus();
      return;
    }
    asstSetReadPlaces();
    const before = id ? asstSetDraft.connections.find(c => c.id === id) : null;
    asstSetEditing = { id: before ? before.id : null };
    $("asstSetConnLegend").textContent = before ? `Edit ${before.name}` : "New connection";
    $("asstSetConnName").value = before ? before.name : "";
    $("asstSetProvider").value = before ? before.provider : "anthropic";
    $("asstSetEndpoint").value = before && before.endpoint ? before.endpoint : "";
    $("asstSetKey").value = "";
    for (const f of ["name", "key", "endpoint"]) asstSetFieldError(f, "");
    $("asstSetConnForm").hidden = false;
    asstSetDrawConnectionFields();
    asstSetDrawConnections();
    $("asstSetConnName").focus();
  }

  function asstSetCloseConnection(focusId, focus = true) {
    asstSetEditing = null;
    $("asstSetKey").value = "";
    $("asstSetConnForm").hidden = true;
    asstSetDrawConnections();
    if (!focus) return;
    const target = focusId ? document.querySelector(`[data-asst-edit="${focusId}"]`) : $("asstSetAdd");
    (target && !target.hidden ? target : $("asstSetAdd"))?.focus();
  }

  /** A try that is still out lets go of the form and of Save: its answer belongs to a form that is gone. */
  function asstSetStopTrying() {
    if ($("asstSetConnDone").getAttribute("aria-disabled") !== "true") return;
    asstSetBusy = false;
    asstSetTrying(false);
  }

  /** Cancel and Escape: a pasted key goes with the form, and that is said (ux review 2026-12-12). */
  function asstSetCancelConnection() {
    const typedKey = !!$("asstSetKey").value;
    asstSetStopTrying();
    asstSetCloseConnection(asstSetEditing && asstSetEditing.id);
    asstSetConnSay(typedKey ? "Not kept, and the key you pasted was not kept either." : "Not kept.");
    asstSetDrawDirty();
  }

  async function asstSetKeepConnection() {
    if (asstSetBusy) return;
    const before = asstSetEditing && asstSetEditing.id ? asstSetDraft.connections.find(c => c.id === asstSetEditing.id) : null;
    for (const f of ["name", "key", "endpoint"]) asstSetFieldError(f, "");
    const checked = asstSetCheckConnection({
      name: $("asstSetConnName").value,
      provider: $("asstSetProvider").value,
      endpoint: $("asstSetEndpoint").value,
      key: $("asstSetKey").value,
    }, before);
    if (checked.problem) {
      asstSetFieldError(checked.field, checked.problem);
      $({ name: "asstSetConnName", key: "asstSetKey", endpoint: "asstSetEndpoint" }[checked.field])?.focus();
      return;
    }
    const kept = checked.connection;
    // A new key, or a server at a new address, is tried here, beside the field it was typed in, rather than at Save
    // (owner, 2026-12-12: the key is tried at once). Save does not ask again for what was tried here.
    const fresh = !!kept.newKey || (kept.provider === "compatible"
      && !(before && before.provider === "compatible" && before.endpoint === kept.endpoint && before.keyChecked !== false));
    let models = null;
    if (fresh) {
      const field = kept.newKey ? "key" : "endpoint";
      const editing = asstSetEditing;
      asstSetBusy = true;
      asstSetTrying(true);
      asstSetConnSay(`Trying ${kept.name}… This takes up to 15 seconds.`);
      try {
        const listed = await root.api("/admin/settings/assistant/models", {
          method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ provider: kept.provider, key: kept.newKey, endpoint: kept.endpoint }),
        });
        if (asstSetEditing !== editing) return;
        models = listed.models || [];
        kept.keyChecked = true;
      } catch (refused) {
        // Cancelled while it was being tried: the answer belongs to a form that is gone.
        if (asstSetEditing !== editing) return;
        asstSetConnSay("");
        asstSetFieldError(field, asstSetTryWords(kept, refused));
        $(field === "key" ? "asstSetKey" : "asstSetEndpoint")?.focus();
        return;
      } finally {
        // Cancelled, it has let go already, and must not let go of a later one.
        if (asstSetEditing === editing) asstSetStopTrying();
      }
    }
    if (before) {
      kept.id = before.id;
      asstSetDraft.connections = asstSetDraft.connections.map(c => (c.id === before.id ? kept : c));
      delete asstSetModelLists[before.id];
    } else {
      kept.id = asstSetNewId(asstSetDraft.connections.map(c => c.id));
      asstSetDraft.connections.push(kept);
      // The first connection is what every place uses until the administrator says otherwise: a connection that
      // nothing uses would leave the screen saying Off after the administrator thought they had turned it on.
      if (asstSetDraft.connections.length === 1) {
        for (const place of (asstSetLast && asstSetLast.places) || Object.keys(ASST_SET_PLACES)) {
          if (!asstSetDraft.uses[place]) asstSetDraft.uses[place] = { connection: kept.id, model: null };
        }
      }
    }
    if (models) asstSetModelLists[kept.id] = models;
    asstSetDrawPlaces();
    asstSetCloseConnection(kept.id);
    asstSetConnSay(asstSetKeptWords(kept.name, models));
    asstSetDrawDirty();
  }

  function asstSetRemoveConnection(id) {
    asstSetReadPlaces();
    const gone = asstSetDraft.connections.find(c => c.id === id);
    if (!gone) return;
    // What Undo puts back: the list and every place's choice as they were.
    const kept = { connections: asstSetDraft.connections.map(c => ({ ...c })), uses: JSON.parse(JSON.stringify(asstSetDraft.uses)), id };
    asstSetDraft.connections = asstSetDraft.connections.filter(c => c.id !== id);
    const off = [];
    for (const place of Object.keys(asstSetDraft.uses)) {
      if (asstSetDraft.uses[place] && asstSetDraft.uses[place].connection === id) { asstSetDraft.uses[place] = null; off.push(place); }
    }
    // The form of the connection just removed goes with it: Keep there had nothing left to change.
    if (asstSetEditing && asstSetEditing.id === id) {
      asstSetStopTrying();
      asstSetCloseConnection(null, false);
    } else asstSetDrawConnections();
    asstSetDrawPlaces();
    asstSetConnSay(asstSetRemovedWords(gone.name, off), false, true);
    asstSetRemoved = kept;
    // Add is hidden while another connection's form is open; Undo is not (ux review 2026-12-27: the focus was dropped).
    ($("asstSetAdd").hidden ? $("asstSetUndoRemove") : $("asstSetAdd")).focus();
    asstSetDrawDirty();
  }

  /** Undo for Remove: the connection and the places that used it, back as they were before it. */
  function asstSetUndoRemove() {
    const kept = asstSetRemoved;
    if (!kept) return;
    asstSetReadPlaces();
    asstSetDraft.connections = kept.connections;
    asstSetDraft.uses = kept.uses;
    asstSetDrawConnections();
    asstSetDrawPlaces();
    const name = (kept.connections.find(c => c.id === kept.id) || {}).name || "The connection";
    document.querySelector(`[data-asst-edit="${CSS.escape(kept.id)}"]`)?.focus();
    asstSetConnSay(asstSetT("{0} is back, with the places that used it.", name));
    asstSetDrawDirty();
  }

  async function asstSetSave() {
    if (asstSetBusy) return;
    if (asstSetEditing) {
      asstSetConnSay("Keep or cancel the connection you are editing first.", true);
      $("asstSetConnDone")?.focus();
      return;
    }
    asstSetConnSay("");
    asstSetReadPlaces();
    for (const place of Object.keys(asstSetDraft.uses)) asstSetPlaceError(place, "");
    asstSetBudgetError("");
    const checked = asstSetCheck(asstSetDraft, asstSetLast && asstSetLast.defaultModels);
    if (checked.problem && checked.budget) {
      asstSetBudgetError(checked.problem, checked.budget);
      $(checked.budget === "org" ? "asstSetBudgetOrg" : "asstSetBudgetMember")?.focus();
      asstSetSay("");
      return;
    }
    if (checked.problem) {
      asstSetPlaceError(checked.place, checked.problem);
      $(`asstSetModel-${checked.place}`)?.focus();
      asstSetSay("");
      return;
    }
    asstSetBusy = true;
    $("asstSetCard")?.setAttribute("aria-busy", "true");
    $("asstSetSave")?.setAttribute("aria-disabled", "true");
    try {
      // A new key is tried before it is kept, so the setting never says On for a key the provider refuses
      // (ux review 2026-12-12: every member would have met the refusal on their first message instead).
      for (const connection of asstSetDraft.connections.filter(c => !c.keyChecked && (c.newKey || (c.provider === "compatible" && !c.keySet && !asstSetLast?.connections?.some(o => o.id === c.id && o.endpoint === c.endpoint))))) {
        asstSetSay(`Checking ${connection.name}…`);
        try {
          const listed = await root.api("/admin/settings/assistant/models", {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ provider: connection.provider, key: connection.newKey, endpoint: connection.endpoint }),
          });
          asstSetModelLists[connection.id] = listed.models || [];
        } catch (refused) {
          if (refused && typeof refused.status === "number") {
            asstSetSay(asstSetT("Nothing was saved, because {0} was refused. {1}", connection.name, asstSetTryWords(connection, refused)), true);
            document.querySelector(`[data-asst-edit="${connection.id}"]`)?.focus();
            return;
          }
          throw refused;
        }
      }
      asstSetSay("Saving…");
      const answer = await root.api("/admin/settings/assistant", {
        method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify(checked.body),
      });
      asstSetShow(answer);
      asstSetSay("Saved.");
      asstSetUsageLoad();
      if (typeof root.asstLoad === "function") root.asstLoad();
      // The helpers ask which places are on once per page; a setting just saved is asked again.
      if (typeof root.asstHelpForget === "function") root.asstHelpForget();
    } catch (e) {
      asstSetSay(e && typeof e.status === "number"
        ? `Not saved: ${e.message || "the server refused it."}`
        : "Not saved. The server could not be reached. Try again.", true);
    } finally {
      asstSetBusy = false;
      $("asstSetCard")?.removeAttribute("aria-busy");
      $("asstSetSave")?.removeAttribute("aria-disabled");
    }
  }

  async function asstSetList(place) {
    if (asstSetBusy) return;
    const connection = asstSetDraft.connections.find(c => c.id === $(`asstSetUse-${place}`).value);
    if (!connection) return;
    asstSetBusy = true;
    const button = document.querySelector(`[data-asst-list="${place}"]`);
    button?.setAttribute("aria-disabled", "true");
    const say = (message, bad = false) => asstSetSayIn(`asstSetModelSays-${place}`, message, bad, true);
    asstSetPlaceError(place, "");
    // Beside the button that asked, not beside Save, which is off the screen (ux review 2026-12-27).
    say(asstSetT("Asking {0}…", connection.name));
    try {
      const stored = asstSetLast && (asstSetLast.connections || []).some(c => c.id === connection.id && c.provider === connection.provider && c.endpoint === connection.endpoint);
      const body = connection.newKey || !stored
        ? { provider: connection.provider, key: connection.newKey, endpoint: connection.endpoint }
        : { connection: connection.id };
      const answer = await root.api("/admin/settings/assistant/models", {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body),
      });
      asstSetModelLists[connection.id] = answer.models || [];
      asstSetDrawPlace(place);
      const n = (answer.models || []).length;
      say(n === 0 ? asstSetT("{0} works, but lists no models.", connection.name)
        : n === 1 ? asstSetT("{0} works. 1 model to choose from in the Model field.", connection.name)
        : asstSetT("{0} works. {1} models to choose from in the Model field.", connection.name, n));
      $(`asstSetModel-${place}`)?.focus();
    } catch (e) {
      say(asstSetTryWords(connection, e), true);
    } finally {
      asstSetBusy = false;
      button?.removeAttribute("aria-disabled");
    }
  }

  document.addEventListener("change", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (!target) return;
    if (target.id === "asstSetUsageMonth") {
      // The total is said when the administrator asks for another month, not on every load (ux review 2026-12-12).
      asstSetUsageLoad().then(() => asstSetSay($("asstSetUsageTotal")?.textContent || ""));
    } else if (target.id === "asstSetProvider") {
      asstSetFieldError("key", "");
      asstSetFieldError("endpoint", "");
      asstSetDrawConnectionFields();
    } else if (target.dataset && target.dataset.asstUse) {
      asstSetPlaceError(target.dataset.asstUse, "");
      asstSetSayIn(`asstSetModelSays-${target.dataset.asstUse}`, "");
      asstSetDrawPlace(target.dataset.asstUse);
    }
    if (target.closest("#asstSetForm") && asstSetDraft) asstSetDrawDirty();
  });

  document.addEventListener("input", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (!target) return;
    if (target.id === "asstSetKey") asstSetFieldError("key", "");
    else if (target.id === "asstSetConnName") asstSetFieldError("name", "");
    else if (target.id === "asstSetEndpoint") { asstSetFieldError("endpoint", ""); asstSetDrawConnectionFields(); }
    else if (target.dataset && target.dataset.asstModel) {
      asstSetPlaceError(target.dataset.asstModel, "");
      asstSetDrawPlace(target.dataset.asstModel);
    }
    else if (target.id === "asstSetBudgetOrg" || target.id === "asstSetBudgetMember") { asstSetBudgetError(""); asstSetDrawBudgetSays(); }
    if (target.closest("#asstSetForm") && asstSetDraft) asstSetDrawDirty();
  });

  document.addEventListener("submit", event => {
    if (!(event.target instanceof Element) || event.target.id !== "asstSetForm") return;
    event.preventDefault();
    asstSetSave();
  });

  document.addEventListener("click", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (!target || !target.closest("#asstSetCard")) return;
    const edit = target.closest("[data-asst-edit]");
    const remove = target.closest("[data-asst-remove]");
    const list = target.closest("[data-asst-list]");
    if (target.closest("#asstSetAdd")) asstSetOpenConnection(null);
    else if (edit) asstSetOpenConnection(edit.dataset.asstEdit);
    else if (remove) asstSetRemoveConnection(remove.dataset.asstRemove);
    else if (target.closest("#asstSetUndoRemove")) asstSetUndoRemove();
    else if (target.closest("#asstSetConnDone")) asstSetKeepConnection();
    else if (target.closest("#asstSetConnCancel")) asstSetCancelConnection();
    else if (target.closest("#asstSetDiscard")) asstSetDiscard(false);
    else if (target.closest("#asstSetDiscardTop")) asstSetDiscard(true);
    else if (target.closest("#asstSetRetry")) asstSetLoad(true).then(() => $($("asstSetUnread").hidden ? "asstSetAdd" : "asstSetRetry")?.focus());
    else if (list) asstSetList(list.dataset.asstList);
  });

  document.addEventListener("keydown", event => {
    if (event.key === "Escape" && asstSetEditing && event.target instanceof Element && event.target.closest("#asstSetConnForm")) {
      event.preventDefault();
      asstSetCancelConnection();
    }
  });

  // Closing or reloading the tab with a change not saved asks first, as the field groups page does.
  root.addEventListener("beforeunload", event => {
    if (!asstSetDirty()) return undefined;
    event.preventDefault();
    event.returnValue = "";
    return "";
  });

  root.asstSetLoad = asstSetLoad;
})(typeof globalThis !== "undefined" ? globalThis : this);
