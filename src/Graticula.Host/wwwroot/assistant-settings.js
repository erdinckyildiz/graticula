/*
  Organization › Settings › Assistant in Studio — ADR-346 §5.3, ADR-348 §3. The administrator adds connections (an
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
    provider === "openai" ? "platform.openai.com" : "console.anthropic.com";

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

  /** What is sent where, said before a connection is kept (ADR-348 §6, the transparency note). */
  function asstSetOutWords(provider, endpoint) {
    const where = provider === "compatible"
      ? `the server at ${asstSetHost(endpoint) || "the address above"}`
      : `${asstSetProviderWords(provider)}, under your organization's account, and billed there`;
    return `What a member writes, what is on their screen, and the content the assistant reads to answer — names, fields and rows of the layers it queries — are sent to ${where}. Nothing is kept on this server after the conversation ends except the audit log of what was done.`;
  }

  function asstSetHost(endpoint) {
    try { return new URL(endpoint).host; } catch { return ""; }
  }

  /** One connection as its list row says it. */
  function asstSetConnectionLine(connection) {
    const what = asstSetProviderWords(connection.provider);
    if (connection.provider === "compatible") {
      const host = asstSetHost(connection.endpoint);
      return `${what} at ${host || "an address not set"}${connection.keySet ? ", with a key" : ""}`;
    }
    if (connection.newKey) return `${what}, new key to be checked when you save`;
    if (!connection.keySet) return `${what}, no key set`;
    return `${what}, key ending in ${connection.keyEnds || "…"}`;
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

  /** What Save would send, or the first place that says why it cannot be sent yet. */
  function asstSetCheck(draft, defaultModels) {
    const uses = {};
    for (const [place, use] of Object.entries(draft.uses || {})) {
      if (!use || !use.connection) continue;
      const connection = (draft.connections || []).find(c => c.id === use.connection);
      if (!connection) return { problem: `${asstSetPlaceWords(place).label} uses a connection that was removed. Choose another.`, place };
      const model = String(use.model || "").trim();
      if (/\s/.test(model)) return { problem: "A model name has no spaces.", place };
      if (!model && !(defaultModels || {})[connection.provider]) {
        return { problem: `Choose a model for ${asstSetPlaceWords(place).label}: ${connection.name} has no default. List models shows what it offers.`, place };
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
      },
    };
  }

  /** The state line: which places are on, with what. */
  function asstSetStateWords(answer) {
    if (!answer) return "Off.";
    const names = Object.fromEntries((answer.connections || []).map(c => [c.id, c.name]));
    const on = (answer.places || Object.keys(ASST_SET_PLACES))
      .filter(p => answer.uses && answer.uses[p] && answer.uses[p].on)
      .map(p => `${asstSetPlaceWords(p).label} (${names[answer.uses[p].connection]}, ${answer.uses[p].modelInUse})`);
    if (on.length === 0) {
      return (answer.connections || []).length === 0
        ? "Off. Members do not see an assistant anywhere."
        : "No place uses a connection yet, so members do not see an assistant anywhere.";
    }
    return `On in ${on.length === 1 ? "1 place" : `${on.length} places`}: ${on.join("; ")}${answer.admin ? ". Conversations may use administration tools" : ""}.`;
  }

  const pure = {
    asstSetProviderWords, asstSetPlaceWords, asstSetKeyHome, asstSetKeyWords, asstSetOutWords, asstSetConnectionLine,
    asstSetNewId, asstSetCheckConnection, asstSetCheck, asstSetStateWords,
  };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  const $ = id => document.getElementById(id);
  const h = text => String(text ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
  let asstSetLast = null;
  let asstSetDraft = null;
  let asstSetEditing = null;
  let asstSetBusy = false;
  const asstSetModelLists = {};

  function asstSetSay(message, bad = false) {
    const line = $("asstSetSays");
    if (!line) return;
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) setTimeout(() => { if ($("asstSetSays") === line) line.textContent = message; }, 30);
  }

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

  function asstSetDrawConnections() {
    const list = $("asstSetConns");
    const connections = asstSetDraft.connections;
    $("asstSetNoConns").hidden = connections.length > 0;
    list.innerHTML = connections.map(c => `
      <li class="asstset-connrow" data-id="${h(c.id)}">
        <span class="asstset-conntext"><strong>${h(c.name)}</strong><span class="hint">${h(asstSetConnectionLine(c))}</span></span>
        <span class="asstset-connactions">
          <button type="button" data-asst-edit="${h(c.id)}" aria-label="Edit ${h(c.name)}">Edit</button>
          <button type="button" data-asst-remove="${h(c.id)}" aria-label="Remove ${h(c.name)}">Remove</button>
        </span>
      </li>`).join("");
    $("asstSetAdd").hidden = connections.length >= 8 || asstSetEditing !== null;
  }

  function asstSetDrawPlaces() {
    const places = (asstSetLast && asstSetLast.places) || Object.keys(ASST_SET_PLACES);
    const options = [`<option value="">None</option>`, ...asstSetDraft.connections.map(c => `<option value="${h(c.id)}">${h(c.name)}</option>`)].join("");
    $("asstSetPlaces").innerHTML = places.map(place => {
      const words = asstSetPlaceWords(place);
      return `
        <div class="asstset-place" data-place="${h(place)}">
          <div class="asstset-placetext"><span class="asstset-placename" id="asstSetPlace-${h(place)}">${h(words.label)}</span>
            <span class="hint">${h(words.hint)}</span></div>
          <label class="asstset-sub" for="asstSetUse-${h(place)}">Connection</label>
          <select id="asstSetUse-${h(place)}" data-asst-use="${h(place)}" aria-describedby="asstSetPlace-${h(place)}">${options}</select>
          <label class="asstset-sub" for="asstSetModel-${h(place)}">Model</label>
          <div class="copyrow">
            <input id="asstSetModel-${h(place)}" data-asst-model="${h(place)}" type="text" list="asstSetModels-${h(place)}"
              autocomplete="off" spellcheck="false" aria-describedby="asstSetModelHint-${h(place)} asstSetModelError-${h(place)}">
            <button type="button" data-asst-list="${h(place)}">List models</button>
          </div>
          <datalist id="asstSetModels-${h(place)}"></datalist>
          <p class="hint bad-inline asstset-error" id="asstSetModelError-${h(place)}" hidden></p>
          <p class="hint" id="asstSetModelHint-${h(place)}"></p>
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
    $(`asstSetModelHint-${place}`).textContent = !connection ? "Off here."
      : fallback ? `Leave empty for ${fallback}, or choose another.` : "Choose a model: List models shows what this connection offers.";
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
  }

  function asstSetShow(answer) {
    asstSetLast = answer;
    asstSetDraft = {
      connections: (answer.connections || []).map(c => ({ ...c, newKey: null })),
      uses: Object.fromEntries(Object.entries(answer.uses || {}).map(([p, u]) => [p, { connection: u.connection, model: u.model }])),
      admin: !!answer.admin,
    };
    asstSetEditing = null;
    $("asstSetConnForm").hidden = true;
    $("asstSetAdmin").checked = asstSetDraft.admin;
    $("asstSetState").textContent = asstSetStateWords(answer);
    asstSetDrawConnections();
    asstSetDrawPlaces();
  }

  async function asstSetLoad(allowed) {
    const card = $("asstSetCard");
    if (!card) return;
    card.hidden = true;
    if (!allowed) return;
    let answer;
    try { answer = await root.api("/admin/settings/assistant"); } catch { return; }
    if (!answer) return;
    asstSetShow(answer);
    asstSetSay("");
    card.hidden = false;
  }

  function asstSetDrawConnectionFields() {
    const provider = $("asstSetProvider").value;
    const before = asstSetEditing && asstSetEditing.id ? asstSetDraft.connections.find(c => c.id === asstSetEditing.id) : null;
    const endpoint = $("asstSetEndpoint").value.trim().replace(/\/+$/, "");
    $("asstSetEndpointRow").hidden = provider !== "compatible";
    $("asstSetKeyHint").textContent = asstSetKeyWords(before, provider, endpoint);
    $("asstSetOut").textContent = asstSetOutWords(provider, endpoint);
  }

  function asstSetOpenConnection(id) {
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

  function asstSetCloseConnection(focusId) {
    asstSetEditing = null;
    $("asstSetConnForm").hidden = true;
    asstSetDrawConnections();
    const target = focusId ? document.querySelector(`[data-asst-edit="${focusId}"]`) : $("asstSetAdd");
    (target && !target.hidden ? target : $("asstSetAdd"))?.focus();
  }

  function asstSetKeepConnection() {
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
    asstSetDrawPlaces();
    asstSetCloseConnection(kept.id);
    asstSetSay(`${kept.name} is in the list. Save to keep it.`);
  }

  function asstSetRemoveConnection(id) {
    asstSetReadPlaces();
    const gone = asstSetDraft.connections.find(c => c.id === id);
    asstSetDraft.connections = asstSetDraft.connections.filter(c => c.id !== id);
    for (const place of Object.keys(asstSetDraft.uses)) {
      if (asstSetDraft.uses[place] && asstSetDraft.uses[place].connection === id) asstSetDraft.uses[place] = null;
    }
    asstSetDrawConnections();
    asstSetDrawPlaces();
    $("asstSetAdd")?.focus();
    asstSetSay(gone ? `${gone.name} was removed from the list, with the places that used it. Save to keep this.` : "");
  }

  async function asstSetSave() {
    if (asstSetBusy) return;
    if (asstSetEditing) {
      asstSetSay("Keep or cancel the connection you are editing first.", true);
      $("asstSetConnDone")?.focus();
      return;
    }
    asstSetReadPlaces();
    for (const place of Object.keys(asstSetDraft.uses)) asstSetPlaceError(place, "");
    const checked = asstSetCheck(asstSetDraft, asstSetLast && asstSetLast.defaultModels);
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
      for (const connection of asstSetDraft.connections.filter(c => c.newKey || (c.provider === "compatible" && !c.keySet && !asstSetLast?.connections?.some(o => o.id === c.id && o.endpoint === c.endpoint)))) {
        asstSetSay(`Checking ${connection.name}…`);
        try {
          const listed = await root.api("/admin/settings/assistant/models", {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ provider: connection.provider, key: connection.newKey, endpoint: connection.endpoint }),
          });
          asstSetModelLists[connection.id] = listed.models || [];
        } catch (refused) {
          if (refused && typeof refused.status === "number") {
            asstSetSay(`${connection.name} was refused, so nothing was saved: ${refused.message || "the provider said no."} Edit it and try again.`, true);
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
    asstSetSay(`Asking ${connection.name}…`);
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
      asstSetSay(n === 0 ? `${connection.name} works, but lists no models.` : `${connection.name} works. ${n === 1 ? "1 model" : `${n} models`} to choose from in the Model field.`);
      $(`asstSetModel-${place}`)?.focus();
    } catch (e) {
      asstSetSay(e && e.message ? e.message : "The provider could not be reached.", true);
    } finally {
      asstSetBusy = false;
      button?.removeAttribute("aria-disabled");
    }
  }

  document.addEventListener("change", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (!target) return;
    if (target.id === "asstSetProvider") {
      asstSetFieldError("key", "");
      asstSetFieldError("endpoint", "");
      asstSetDrawConnectionFields();
    } else if (target.dataset && target.dataset.asstUse) {
      asstSetPlaceError(target.dataset.asstUse, "");
      asstSetDrawPlace(target.dataset.asstUse);
    }
  });

  document.addEventListener("input", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (!target) return;
    if (target.id === "asstSetKey") asstSetFieldError("key", "");
    else if (target.id === "asstSetConnName") asstSetFieldError("name", "");
    else if (target.id === "asstSetEndpoint") { asstSetFieldError("endpoint", ""); asstSetDrawConnectionFields(); }
    else if (target.dataset && target.dataset.asstModel) asstSetPlaceError(target.dataset.asstModel, "");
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
    else if (target.closest("#asstSetConnDone")) asstSetKeepConnection();
    else if (target.closest("#asstSetConnCancel")) asstSetCloseConnection(asstSetEditing && asstSetEditing.id);
    else if (list) asstSetList(list.dataset.asstList);
  });

  document.addEventListener("keydown", event => {
    if (event.key === "Escape" && asstSetEditing && event.target instanceof Element && event.target.closest("#asstSetConnForm")) {
      event.preventDefault();
      asstSetCloseConnection(asstSetEditing.id);
    }
  });

  root.asstSetLoad = asstSetLoad;
})(typeof globalThis !== "undefined" ? globalThis : this);
