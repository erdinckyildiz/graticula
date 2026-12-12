/*
  Organization › Settings › Assistant in Studio — ADR-346 §5.3. The administrator chooses a provider, enters the
  organization's own API key and picks a model; with no provider and key, no member sees an assistant. The setting is
  the one GET/PUT /admin/settings/assistant stores. The key is write-only: the server keeps it sealed and says only that
  one is set and how it ends, so the field is always empty and an empty field keeps the key.

  Its own file, and every name in it starts with `asstSet`: Studio's classic scripts share one namespace. Unlike the MCP
  switch beside it this card has a Save button, because a key is typed rather than ticked and a half-typed key must not
  be sent.
*/
(function (root) {
  "use strict";

  const asstSetProviderWords = provider =>
    provider === "anthropic" ? "Anthropic (Claude)" : provider === "openai" ? "OpenAI" : "Off";

  /** Where a provider's key is made, for the hint under the field. */
  const asstSetKeyHome = provider =>
    provider === "openai" ? "platform.openai.com" : "console.anthropic.com";

  /** The hint under the key field, for the setting the server holds and the provider chosen in the form. */
  function asstSetKeyWords(answer, provider) {
    const same = answer && answer.provider === provider;
    if (same && answer.keySet) {
      return answer.keyEnds
        ? `A key is set, ending in ${answer.keyEnds}. Leave this empty to keep it, or paste a new one to replace it.`
        : "A key is set. Leave this empty to keep it, or paste a new one to replace it.";
    }
    return `Paste an API key from ${asstSetKeyHome(provider)}. A Claude or ChatGPT subscription is not an API key: API use is billed separately, to the account the key belongs to.`;
  }

  /** What is sent to a provider, said before the setting is saved. */
  const asstSetOutWords = provider =>
    `Conversations, and the content the assistant reads to answer them, are sent to ${asstSetProviderWords(provider)} under your organization's account and billed there.`;

  /** The state line. */
  function asstSetStateWords(answer) {
    if (!answer || answer.provider === "off" || !answer.provider) return "Off. Members do not see an assistant.";
    if (!answer.keySet) return `${asstSetProviderWords(answer.provider)} is chosen, but no key is set, so members do not see an assistant yet.`;
    if (!answer.modelInUse) return `${asstSetProviderWords(answer.provider)}, with a key, but no model is chosen yet.`;
    return `On: ${asstSetProviderWords(answer.provider)}, model ${answer.modelInUse}${answer.admin ? ", with administration tools" : ""}.`;
  }

  /**
   * What the form would send, or the sentence that says why it cannot be sent yet: a provider needs a key, and
   * OpenAI needs a model, because Graticula names no OpenAI model of its own.
   */
  function asstSetCheck(form, answer) {
    const provider = form.provider || "off";
    if (provider === "off") return { body: { provider: "off" } };
    const key = String(form.key || "").trim();
    const keyKept = answer && answer.provider === provider && answer.keySet;
    if (!key && !keyKept) return { problem: "Enter the API key.", field: "key" };
    const model = String(form.model || "").trim();
    if (!model && provider === "openai") return { problem: "Choose a model. List models shows what your key can use.", field: "model" };
    if (/\s/.test(model)) return { problem: "A model name has no spaces.", field: "model" };
    const body = { provider, model: model || null, admin: !!form.admin };
    if (key) body.key = key;
    return { body };
  }

  const pure = { asstSetProviderWords, asstSetKeyHome, asstSetKeyWords, asstSetOutWords, asstSetStateWords, asstSetCheck };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  const $ = id => document.getElementById(id);
  let asstSetLast = null;
  let asstSetBusy = false;

  function asstSetSay(message, bad = false) {
    const line = $("asstSetSays");
    if (!line) return;
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) setTimeout(() => { if ($("asstSetSays") === line) line.textContent = message; }, 30);
  }

  /** Draws the fields for the provider chosen in the form, against what the server holds. */
  function asstSetDrawFields() {
    const provider = $("asstSetProvider").value;
    const on = provider !== "off";
    $("asstSetFields").hidden = !on;
    if (!on) return;
    $("asstSetKeyHint").textContent = asstSetKeyWords(asstSetLast, provider);
    $("asstSetOut").textContent = asstSetOutWords(provider);
    const fallback = asstSetLast && asstSetLast.defaultModels ? asstSetLast.defaultModels[provider] : null;
    $("asstSetModel").placeholder = "";
    $("asstSetModelHint").textContent = fallback
      ? `Leave empty for ${fallback}, or choose another.`
      : "OpenAI's models change often, so Graticula names none: list what your key can use and choose one.";
  }

  function asstSetShow(answer) {
    asstSetLast = answer;
    $("asstSetProvider").value = answer && answer.provider ? answer.provider : "off";
    $("asstSetKey").value = "";
    $("asstSetModel").value = (answer && answer.model) || "";
    $("asstSetAdmin").checked = !!(answer && answer.admin);
    $("asstSetState").textContent = asstSetStateWords(answer);
    asstSetDrawFields();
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

  /** A field's own error, under it and named by it (ux review 2026-12-12); empty clears it. */
  function asstSetFieldError(field, message) {
    const input = $(field === "key" ? "asstSetKey" : "asstSetModel");
    const line = $(field === "key" ? "asstSetKeyError" : "asstSetModelError");
    if (!input || !line) return;
    line.textContent = message || "";
    line.hidden = !message;
    if (message) input.setAttribute("aria-invalid", "true"); else input.removeAttribute("aria-invalid");
  }

  async function asstSetSave() {
    if (asstSetBusy) return;
    asstSetFieldError("key", "");
    asstSetFieldError("model", "");
    const checked = asstSetCheck({
      provider: $("asstSetProvider").value,
      key: $("asstSetKey").value,
      model: $("asstSetModel").value,
      admin: $("asstSetAdmin").checked,
    }, asstSetLast);
    if (checked.problem) {
      asstSetFieldError(checked.field, checked.problem);
      asstSetSay("");
      $(checked.field === "key" ? "asstSetKey" : "asstSetModel")?.focus();
      return;
    }
    asstSetBusy = true;
    $("asstSetCard")?.setAttribute("aria-busy", "true");
    $("asstSetSave")?.setAttribute("aria-disabled", "true");
    try {
      // A new key is tried before it is kept, so the setting never says On for a key the provider refuses
      // (ux review 2026-12-12: every member would have met the refusal on their first message instead).
      if (checked.body.key) {
        asstSetSay("Checking the key with the provider…");
        try {
          await root.api("/admin/settings/assistant/models", {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ provider: checked.body.provider, key: checked.body.key }),
          });
        } catch (refused) {
          if (refused && typeof refused.status === "number") {
            asstSetFieldError("key", `${asstSetProviderWords(checked.body.provider)} refused this key, so it was not saved. ${refused.message || ""}`.trim());
            asstSetSay("");
            $("asstSetKey")?.focus();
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

  async function asstSetList() {
    if (asstSetBusy) return;
    const provider = $("asstSetProvider").value;
    const key = $("asstSetKey").value.trim();
    asstSetBusy = true;
    $("asstSetList")?.setAttribute("aria-disabled", "true");
    asstSetSay("Asking the provider…");
    try {
      const answer = await root.api("/admin/settings/assistant/models", {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(key ? { provider, key } : { provider }),
      });
      const list = $("asstSetModels");
      list.replaceChildren(...(answer.models || []).map(id => { const o = document.createElement("option"); o.value = id; return o; }));
      const n = (answer.models || []).length;
      asstSetSay(n === 0 ? "The key works, but it lists no models." : `The key works. ${n === 1 ? "1 model" : `${n} models`} to choose from in the Model field.`);
      $("asstSetModel")?.focus();
    } catch (e) {
      asstSetSay(e && e.message ? e.message : "The provider could not be reached.", true);
    } finally {
      asstSetBusy = false;
      $("asstSetList")?.removeAttribute("aria-disabled");
    }
  }

  document.addEventListener("change", event => {
    if (event.target instanceof Element && event.target.id === "asstSetProvider") {
      asstSetFieldError("key", "");
      asstSetFieldError("model", "");
      asstSetDrawFields();
    }
  });

  document.addEventListener("input", event => {
    const id = event.target instanceof Element ? event.target.id : "";
    if (id === "asstSetKey") asstSetFieldError("key", "");
    else if (id === "asstSetModel") asstSetFieldError("model", "");
  });

  document.addEventListener("submit", event => {
    if (!(event.target instanceof Element) || event.target.id !== "asstSetForm") return;
    event.preventDefault();
    asstSetSave();
  });

  document.addEventListener("click", event => {
    if (event.target instanceof Element && event.target.closest("#asstSetList")) asstSetList();
  });

  root.asstSetLoad = asstSetLoad;
})(typeof globalThis !== "undefined" ? globalThis : this);
