/*
  Settings › Feature layer › Change tracking — D-470, ADR-311 §5.2. A hosted feature service's owner turns change
  tracking on and off here, through the same door ArcGIS's clients use: `updateDefinition`'s `capabilities` at
  `/rest/admin/services/…/FeatureServer`, with `ChangeTracking` added or taken out of the capabilities the
  administration document reads back. Nothing here is a second way to store the switch.

  Its own file, and every name in it starts with `ctk`: Studio's classic scripts share one namespace. The control is a
  button that says what it will do (Turn on, Turn off), beside the state it reads, as Keep history's is on the same page.
  While a change is sent it is `aria-disabled` with a busy guard, not `disabled`, so the focus it has stays on it. What
  happened is said in a region with aria-live that is on the page before the sentence arrives.
*/
(function (root) {
  "use strict";

  const CAPABILITY = "ChangeTracking";

  /** The capabilities to send: what the administration document said, with ChangeTracking added or taken out. */
  function ctkCapabilities(said, on) {
    const parts = String(said || "").split(",").map(p => p.trim()).filter(Boolean)
      .filter(p => p.toLowerCase() !== CAPABILITY.toLowerCase());
    if (!parts.some(p => p.toLowerCase() === "query")) parts.unshift("Query");
    if (on) parts.push(CAPABILITY);
    return parts.join(",");
  }

  /** Whether a capabilities string names ChangeTracking. */
  const ctkNames = caps => String(caps || "").split(",").some(p => p.trim().toLowerCase() === CAPABILITY.toLowerCase());

  /**
   * The state, from the two documents: the switch is the administration document's (the owner's wish), and whether it
   * is offered is the service document's, which says ChangeTracking only while every layer keeps its history (§5.1).
   */
  function ctkState(adminDoc, serviceDoc) {
    const on = ctkNames(adminDoc?.capabilities);
    const offered = ctkNames(serviceDoc?.capabilities);
    return { on, offered, stalled: on && !offered };
  }

  /**
   * What the page says the state is: a word, so the button beside it does not move when it changes (UX review
   * 2026-12-10, C1). A layer that stopped keeping its history is said on its own line (ctkStalledWords).
   */
  const ctkStateWords = state => (state.on ? "On" : "Off");

  /** The line under the state when tracking is on but a layer below keeps no history; "" otherwise. */
  const ctkStalledWords = state => (state.stalled
    ? "Apps cannot download changes yet: a layer below no longer keeps its edit history. Turn Keep history on for it."
    : "");

  /** What the button shows; its name for a screen reader says what it turns (C2). */
  const ctkButtonWords = state => (state.on ? "Turn off" : "Turn on");
  const ctkButtonName = state => (state.on ? "Turn off change tracking" : "Turn on change tracking");

  /** What is said after a change was made. */
  const ctkDoneSentence = state => (state.on ? "Change tracking is on." : "Change tracking is off.");

  const pure = { ctkCapabilities, ctkNames, ctkState, ctkStateWords, ctkStalledWords, ctkButtonWords, ctkButtonName, ctkDoneSentence };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }
  root.GraticulaChangeTracking = pure;

  const $ = id => document.getElementById(id);

  /** The service the box was last drawn for, and whether a change is on its way. */
  let ctkService = null;
  let ctkBusy = false;

  const ctkPath = s => (s.folder ? `${encodeURIComponent(s.folder)}/` : "") + encodeURIComponent(s.name);
  const ctkAdminUrl = s => `/rest/admin/services/${ctkPath(s)}/FeatureServer`;
  const ctkServiceUrl = s => `/rest/services/${ctkPath(s)}/FeatureServer?f=json`;

  /** A GET of either document; the server's refusal, which may arrive as 200 with an error, thrown. */
  async function ctkGet(url) {
    const answer = await root.api(url);
    if (answer?.error) throw new Error(answer.error.message || "The server refused it.");
    return answer;
  }

  /** A line in the live region, emptied first so the same sentence twice is said twice. */
  function ctkSay(message, bad = false) {
    const line = $("ctkSays");
    if (!line) return;
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) setTimeout(() => { if ($("ctkSays") === line) line.textContent = message; }, 30);
  }

  /** Reads both documents and draws the state and the button; null on a failure, which is said. */
  async function ctkRead() {
    const s = ctkService;
    const stateBox = $("ctkState");
    const button = $("ctkToggle");
    if (!s || !stateBox) return null;
    try {
      const [admin, service] = await Promise.all([ctkGet(`${ctkAdminUrl(s)}?f=json`), ctkGet(ctkServiceUrl(s))]);
      if (ctkService !== s || !$("ctkState")) return null;
      const state = ctkState(admin, service);
      stateBox.textContent = ctkStateWords(state);
      const stalled = $("ctkStalled");
      if (stalled) { stalled.textContent = ctkStalledWords(state); stalled.hidden = !state.stalled; }
      if (button) {
        button.hidden = false;
        button.textContent = ctkButtonWords(state);
        button.setAttribute("aria-label", ctkButtonName(state));
        button.dataset.on = state.on ? "1" : "0";
        button.dataset.capabilities = admin?.capabilities || "";
      }
      return state;
    } catch (e) {
      stateBox.textContent = `Could not be read: ${e.message || e}`;
      return null;
    }
  }

  /** The box's markup: the state, the button, what it does, and the live region. */
  function ctkMarkup() {
    return `
      <h4 id="ctkHead">Change tracking</h4>
      <div class="setting"><span class="q">Status:</span>
        <span class="val" id="ctkState">reading…</span>
        <button type="button" class="tiny" id="ctkToggle" aria-describedby="ctkState" hidden>Turn on</button></div>
      <p class="hint bad-inline" id="ctkStalled" hidden></p>
      <p class="hint" id="ctkWhat">When on, apps that sync this layer (ArcGIS Pro, Field Maps, integrations) download only
        what changed since they last checked, not the whole layer (extractChanges). Every layer keeps its edit history
        while this is on. Turning it off stops that; history already kept stays.</p>
      <p class="hint" id="ctkSays" role="status" aria-live="polite"></p>`;
  }

  /**
   * Draws the box into `box` for one service and reads its state. Called by Settings › Feature layer with the service
   * open; the box is left empty where the switch cannot be had (a registered layer, a view), which the caller decides.
   */
  function ctkDraw(box, service) {
    if (!box) return;
    ctkService = { name: service.name, folder: service.folder || "" };
    ctkBusy = false;
    box.innerHTML = ctkMarkup();
    ctkRead();
  }

  /** Sends the change, then reads both documents again and says what came of it. */
  async function ctkToggle(button) {
    if (ctkBusy || !ctkService) return;
    const s = ctkService;
    const want = button.dataset.on !== "1";
    ctkBusy = true;
    button.setAttribute("aria-disabled", "true");
    ctkSay(want ? "Turning change tracking on…" : "Turning change tracking off…");
    try {
      const answer = await root.api(`${ctkAdminUrl(s)}/updateDefinition`, {
        method: "POST",
        headers: { "Content-Type": "application/x-www-form-urlencoded" },
        body: new URLSearchParams({
          updateDefinition: JSON.stringify({ capabilities: ctkCapabilities(button.dataset.capabilities, want) }),
          f: "json",
        }),
      });
      if (answer?.error) throw new Error(answer.error.message || "The server refused it.");
      if (ctkService !== s) return;
      // Turning it on starts each layer's history, which Keep history below shows: read again, not left saying Off.
      if (typeof root.fillLayerStewardship === "function") root.fillLayerStewardship();
      const state = await ctkRead();
      if (state) ctkSay([ctkDoneSentence(state), ctkStalledWords(state)].filter(Boolean).join(" "));
    } catch (e) {
      if (ctkService === s) ctkSay(`Not changed: ${e.message || e}`, true);
    } finally {
      ctkBusy = false;
      const now = $("ctkToggle");
      if (now) now.removeAttribute("aria-disabled");
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#ctkToggle") : null;
    if (t) ctkToggle(t);
  });

  root.ctkDraw = ctkDraw;
  root.ctkRefresh = () => (ctkService && !ctkBusy ? ctkRead() : null);
})(typeof globalThis !== "undefined" ? globalThis : this);
