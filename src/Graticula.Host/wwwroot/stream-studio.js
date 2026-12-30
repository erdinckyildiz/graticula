/*
  New item › Stream service — ADR-324 §5.10. A title, a schema from a template or from one of the caller's hosted
  layers, the field that names each track, and — when the schema came from a layer — whether that layer keeps each
  track's latest observation. `POST /content/streams` makes it, and the live-feed page (stream.html) opens on it.
  Its own file, with prefixed names, because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const S = () => window.GraticulaStream;
  const sstEscape = text => String(text ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);

  const LOST = "The server could not be reached. What you entered is still here; try again.";

  let sstSchema = null;      // { geometryType, fields, left, trackIdField, startTimeField }
  let sstLayer = null;       // { service, layer } when the schema came from a hosted layer
  let sstLayers = null;      // the hosted feature services, once listed
  let sstFeed = null;        // { feed, secret } when the schema came from an address (ADR-381 §5.2)

  function sstToken() {
    try { return sessionStorage.getItem("gis-token"); } catch { return null; }
  }

  function sstHeaders() {
    const headers = { Accept: "application/json" };
    const token = sstToken();
    if (token) headers.Authorization = "Bearer " + token;
    return headers;
  }

  function sstSay(text, bad, where = "sstSays") {
    const says = $(where);
    if (!says) return;
    says.textContent = text;
    says.classList.toggle("bad-inline", !!bad);
    if (text) says.scrollIntoView({ block: where === "sstSays" ? "nearest" : "center" });
  }

  function sstDraw() {
    $("addItemTitle").textContent = "New stream service";
    const templates = Object.entries(S().TEMPLATES)
      .map(([key, t]) => `<option value="template:${key}">${sstEscape(t.label)}</option>`).join("");
    $("addItemBody").innerHTML = `
      <div class="stacked"><label for="sstTitle">Title</label>
        <input type="text" id="sstTitle" maxlength="250" autocomplete="off" aria-describedby="sstTitleSays">
        <span class="hint bad-inline" id="sstTitleSays" hidden></span></div>
      <div class="stacked"><label for="sstFrom">Fields</label>
        <select id="sstFrom" aria-describedby="sstFields">${templates}<option value="layer">From one of my hosted layers…</option><option value="address">From an address the server reads…</option></select></div>
      <div id="sstAddressRow" hidden>
        <div class="stacked"><label for="sstUrl">Web address</label>
          <input type="text" id="sstUrl" inputmode="url" maxlength="2048" autocomplete="off" spellcheck="false" dir="ltr" translate="no" aria-describedby="sstUrlHint sstUrlSays">
          <span class="hint" id="sstUrlHint">An https:// address of JSON, GeoJSON, Esri features, CSV or RSS, read every minute, or a wss:// address that stays open.</span>
          <span class="hint bad-inline" id="sstUrlSays" hidden></span></div>
        <details class="sstMore"><summary>Key or password</summary>
          <div class="stacked"><label for="sstSecret">Secret</label>
            <input type="password" id="sstSecret" maxlength="2000" autocomplete="new-password" aria-describedby="sstSecretHint">
            <span class="hint" id="sstSecretHint">Kept encrypted and never shown again. Sent in the header below, or where the address says {secret}.</span></div>
          <div class="stacked"><label for="sstHeader">Header to send it in</label>
            <input type="text" id="sstHeader" maxlength="100" autocomplete="off" spellcheck="false" dir="ltr" translate="no" aria-describedby="sstHeaderHint">
            <span class="hint" id="sstHeaderHint">X-Api-Key and Authorization are the usual ones.</span></div>
        </details>
        <p><button type="button" id="sstRead">Read the address</button></p>
        <p class="hint" id="sstReadSays" role="status" aria-live="polite"></p>
      </div>
      <div class="stacked" id="sstLayerRow" hidden><label for="sstLayer">Hosted layer</label>
        <select id="sstLayer"><option value="">Loading your layers…</option></select></div>
      <p class="hint" id="sstFields"></p>
      <div class="stacked"><label for="sstTrack">Track id field</label>
        <select id="sstTrack" aria-describedby="sstTrackHint"></select>
        <span class="hint" id="sstTrackHint">Observations with the same value are one moving thing: a vehicle, a sensor.</span></div>
      <label class="check" id="sstLatestRow" hidden><input type="checkbox" id="sstLatest">
        <span>Keep each track's latest observation in this layer</span></label>
      <p class="hint" id="sstPostHint">Observations are POSTed to the stream over HTTP and pushed to every map that subscribes. The next
        page shows the address to POST to and a sample request.</p>
      <p class="hint" id="sstSays" role="status" aria-live="polite"></p>`;
    $("addItemFoot").innerHTML = `
      <button type="button" class="ghost" id="sstBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="sstCancel">Cancel</button>
      <button type="button" class="primary" id="sstCreate">Create stream</button>`;
    sstUseTemplate(Object.keys(S().TEMPLATES)[0]);
    sstFocusTitle();
    $("sstTitle").addEventListener("input", () => {
      $("sstTitle").removeAttribute("aria-invalid");
      $("sstTitleSays").hidden = true;
      $("sstTitleSays").textContent = "";
    });
    $("sstFrom").addEventListener("change", sstFromChanged);
    $("sstLayer").addEventListener("change", sstLayerChanged);
    // What was read is of the address as it was: another address is read again before a stream is made of it.
    for (const id of ["sstUrl", "sstSecret", "sstHeader"]) $(id).addEventListener("input", () => {
      sstBadUrl("");
      sstSay("", false, "sstReadSays");
      sstSay("");
      if (sstFeed) { sstFeed = null; sstSchema = null; sstShowSchema(); }
    });
  }

  /** The title field, with the dialog scrolled to its top first: on a short phone it opened scrolled past it. */
  function sstFocusTitle() {
    for (const box of [$("addItem"), $("addItemBody")]) if (box) box.scrollTop = 0;
    $("sstTitle").focus({ preventScroll: true });
  }

  function sstUseTemplate(key) {
    const t = S().TEMPLATES[key];
    sstSchema = { geometryType: t.geometryType, fields: t.fields, left: [], trackIdField: t.trackIdField, startTimeField: t.startTimeField };
    sstLayer = null;
    sstFeed = null;
    sstShowSchema();
  }

  function sstBadUrl(text) {
    if (text) $("sstUrl").setAttribute("aria-invalid", "true"); else $("sstUrl").removeAttribute("aria-invalid");
    $("sstUrlSays").textContent = text;
    $("sstUrlSays").hidden = !text;
  }

  /** Reads the address once and takes the stream's fields from what it answers. */
  async function sstRead(button) {
    if (button.getAttribute("aria-disabled") === "true") return;
    const url = $("sstUrl").value.trim();
    if (!/^(https?|wss?):\/\/./i.test(url)) {
      sstBadUrl("Enter an address that starts with https:// or wss://.");
      $("sstUrl").focus();
      return;
    }
    button.setAttribute("aria-disabled", "true");
    const secret = $("sstSecret").value || null, header = $("sstHeader").value.trim();
    const feed = { url, everySeconds: 60, ...(header ? { headerName: header } : {}) };
    sstSay("");
    sstSay(/^ws/i.test(url) ? "Listening for up to 10 seconds…" : "Reading the address…", false, "sstReadSays");
    try {
      const response = await fetch("/content/streams/try-feed", {
        method: "POST", headers: { ...sstHeaders(), "Content-Type": "application/json" }, body: JSON.stringify({ feed, feedSecret: secret }) }).catch(() => { throw new Error(LOST); });
      const got = await response.json().catch(() => null);
      if (got && got.error && got.error.field === "secret") $("sstAddressRow").querySelector("details").open = true;
      if (!response.ok || !got || got.error) throw new Error((got && got.error && got.error.message) || `The server answered ${response.status}.`);
      if ($("sstFrom")?.value !== "address" || $("sstUrl").value.trim() !== url) return;
      if (!got.fields.length) throw new Error("The address answered, and its list is empty, so its fields are not known. Read it again when it has entries.");
      if (!got.geometryType) throw new Error("The answer has no positions this page can find by their names. Make the stream from a template, then name its values under Processing.");
      sstSchema = S().fromFeed(got);
      sstFeed = { feed: { ...feed, map: S().feedMap(got) }, secret };
      sstShowSchema();
      sstSay(`Read. Entries: ${got.count}.`, false, "sstReadSays");
    } catch (e) {
      sstSay(e.message, true, "sstReadSays");
    } finally {
      button.removeAttribute("aria-disabled");
    }
  }

  /** The schema's fields said in one line, and the track choice filled from them. */
  function sstShowSchema() {
    const fields = sstSchema ? sstSchema.fields : [], address = $("sstFrom").value === "address";
    const line = !sstSchema && !address ? "The fields are taken from the layer." : !sstSchema ? "The fields are taken from what the address answers." : fields.length ? `Fields: ${fields.map(f => f.name).join(", ")}.` : "No field a stream can carry.";
    const left = sstSchema && sstSchema.left.length ? `Left out, as a stream cannot carry their type: ${sstSchema.left.join(", ")}.` : "";
    // Two sentences, each a node of its own, so that each is translated.
    $("sstFields").innerHTML = `<span>${sstEscape(line)}</span>${left ? ` <span>${sstEscape(left)}</span>` : ""}`;
    const choices = S().trackChoices(fields);
    $("sstTrack").innerHTML = choices.length
      ? choices.map(n => `<option value="${sstEscape(n)}"${sstSchema && n === sstSchema.trackIdField ? " selected" : ""}>${sstEscape(n)}</option>`).join("")
      : `<option value="">${sstSchema ? "No text or whole-number field" : address ? "Read the address first" : "Choose a layer first"}</option>`;
    $("sstTrack").disabled = !choices.length;
    $("sstPostHint").hidden = address;
    $("sstLatestRow").hidden = !sstLayer;
    if (!sstLayer) $("sstLatest").checked = false;
  }

  async function sstFromChanged() {
    const value = $("sstFrom").value;
    sstSay("");
    sstSay("", false, "sstReadSays");
    $("sstLayerRow").hidden = value !== "layer";
    $("sstAddressRow").hidden = value !== "address";
    if (value.startsWith("template:")) {
      sstUseTemplate(value.slice("template:".length));
      return;
    }
    sstSchema = null;
    sstLayer = null;
    sstFeed = null;
    sstShowSchema();
    if (value === "address") return;
    if (sstLayers) return;
    try {
      const listed = await (await fetch("/rest/services/hosted?f=json", { headers: sstHeaders() })).json();
      sstLayers = (listed.services || []).filter(s => s.type === "FeatureServer").map(s => s.name);
      $("sstLayer").innerHTML = sstLayers.length
        ? `<option value="">Choose a layer</option>` + sstLayers.map(n => `<option value="${sstEscape(n)}">${sstEscape(n.replace(/^hosted\//, ""))}</option>`).join("")
        : `<option value="">You have no hosted layers</option>`;
    } catch (e) {
      $("sstLayer").innerHTML = `<option value="">Your layers could not be listed</option>`;
      sstSay(`Your hosted layers could not be listed: ${e.message}.`, true);
    }
  }

  async function sstLayerChanged() {
    const service = $("sstLayer").value;
    sstSchema = null;
    sstLayer = null;
    sstShowSchema();
    if (!service) return;
    sstSay("Reading the layer's fields…");
    try {
      const layer = await (await fetch(`/rest/services/${service.split("/").map(encodeURIComponent).join("/")}/FeatureServer/0?f=json`, { headers: sstHeaders() })).json();
      if (layer.error) throw new Error(layer.error.message);
      sstSchema = S().fromLayer(layer);
      sstLayer = { service, layer: 0 };
      sstShowSchema();
      sstSay(sstSchema.geometryType ? "" : "That layer's geometry is not one a stream carries; choose another.", !sstSchema.geometryType);
    } catch (e) {
      sstSay(`The layer could not be read: ${String(e.message).replace(/\.+$/, "")}.`, true);
    }
  }

  function sstNoTitle() {
    // Said under the field it is about, and read with it (UX review 2026-12-08, m10).
    $("sstTitleSays").textContent = "Give the stream a title.";
    $("sstTitleSays").hidden = false;
    $("sstTitle").setAttribute("aria-invalid", "true");
    sstFocusTitle();
  }

  async function sstCreate(button) {
    if (!$("sstTitle").value.trim()) { sstNoTitle(); return; }
    if (!sstSchema) {
      const address = $("sstFrom").value === "address";
      sstSay(address ? "Read the address first." : "Choose a template or a layer.", true);
      $(address ? "sstRead" : "sstFrom").focus();
      return;
    }
    const body = S().definition({
      title: $("sstTitle").value,
      schema: sstSchema,
      trackIdField: $("sstTrack").value,
      latest: $("sstLatest").checked ? sstLayer : null,
    });
    const said = S().problems(body);
    if (said.length) {
      sstSay(said[0], true);
      return;
    }
    button.disabled = true;
    sstSay("Creating…");
    try {
      const response = await fetch("/content/streams", {
        method: "POST", headers: { ...sstHeaders(), "Content-Type": "application/json" }, body: JSON.stringify(body),
      }).catch(() => { throw new Error(LOST); });
      const answer = await response.json().catch(() => null);
      if (!response.ok || !answer || answer.error || !answer.id) {
        const error = answer && answer.error;
        throw new Error((error && [error.message, ...(error.details || [])].join(" ")) || `${response.status}`);
      }
      if (sstFeed) {
        // The stream is there whatever becomes of this, so its page is opened either way and says what is wrong.
        const saved = await fetch(`/content/streams/${encodeURIComponent(answer.id)}/rules`, {
          method: "PUT", headers: { ...sstHeaders(), "Content-Type": "application/json" },
          body: JSON.stringify({ rules: { feed: sstFeed.feed }, feedSecret: sstFeed.secret, version: 0 }) }).catch(() => null);
        if (!saved || !saved.ok) {
          const why = saved ? ((await saved.json().catch(() => null)) || {}).error : null;
          // Not the secret: it is typed again, and nothing keeps it here.
          try { sessionStorage.setItem("graticula-stream-unsaved", JSON.stringify({ url: sstFeed.feed.url, header: sstFeed.feed.headerName, why: why ? why.message : LOST })); } catch { /* private mode */ }
          location.assign(`/studio/stream.html?id=${encodeURIComponent(answer.id)}&feed=unsaved`);
          return;
        }
      }
      location.assign(`/studio/stream.html?id=${encodeURIComponent(answer.id)}`);
    } catch (e) {
      sstSay(`The stream was not created: ${String(e.message).replace(/\.+$/, "")}.`, true);
      button.disabled = false;
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindStream, #sstBack, #sstCancel, #sstCreate, #sstRead") : null;
    if (!t) return;
    if (t.id === "kindStream") sstDraw();
    else if (t.id === "sstBack") {
      // The New item dialog's first screen, which console.js draws.
      if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } // eslint-disable-line no-undef
    } else if (t.id === "sstCancel") $("addItem").close();
    else if (t.id === "sstCreate") sstCreate(t);
    else if (t.id === "sstRead") sstRead(t);
  });
})();
