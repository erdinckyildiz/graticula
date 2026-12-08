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

  let sstSchema = null;      // { geometryType, fields, left, trackIdField, startTimeField }
  let sstLayer = null;       // { service, layer } when the schema came from a hosted layer
  let sstLayers = null;      // the hosted feature services, once listed

  function sstToken() {
    try { return sessionStorage.getItem("gis-token"); } catch { return null; }
  }

  function sstHeaders() {
    const headers = { Accept: "application/json" };
    const token = sstToken();
    if (token) headers.Authorization = "Bearer " + token;
    return headers;
  }

  function sstSay(text, bad) {
    const says = $("sstSays");
    if (!says) return;
    says.textContent = text;
    says.classList.toggle("bad-inline", !!bad);
  }

  function sstDraw() {
    $("addItemTitle").textContent = "New stream service";
    const templates = Object.entries(S().TEMPLATES)
      .map(([key, t]) => `<option value="template:${key}">Template: ${sstEscape(t.label)} (${t.fields.map(f => sstEscape(f.name)).join(", ")})</option>`).join("");
    $("addItemBody").innerHTML = `
      <div class="stacked"><label for="sstTitle">Title</label>
        <input type="text" id="sstTitle" maxlength="250" autocomplete="off" aria-describedby="sstTitleSays">
        <span class="hint bad-inline" id="sstTitleSays" hidden></span></div>
      <div class="stacked"><label for="sstFrom">Fields</label>
        <select id="sstFrom" aria-describedby="sstFields">${templates}<option value="layer">From one of my hosted layers…</option></select></div>
      <div class="stacked" id="sstLayerRow" hidden><label for="sstLayer">Hosted layer</label>
        <select id="sstLayer"><option value="">Loading your layers…</option></select></div>
      <p class="hint" id="sstFields"></p>
      <div class="stacked"><label for="sstTrack">Track id field</label>
        <select id="sstTrack" aria-describedby="sstTrackHint"></select>
        <span class="hint" id="sstTrackHint">Observations with the same value are one moving thing: a vehicle, a sensor.</span></div>
      <label class="check" id="sstLatestRow" hidden><input type="checkbox" id="sstLatest">
        <span>Keep each track's latest observation in this layer</span></label>
      <p class="hint">Observations are POSTed to the stream over HTTP and pushed to every map that subscribes. The next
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
    sstShowSchema();
  }

  /** The schema's fields said in one line, and the track choice filled from them. */
  function sstShowSchema() {
    const fields = sstSchema ? sstSchema.fields : [];
    const line = fields.length ? `${S().count(fields.length, "field", "fields")}: ${fields.map(f => f.name).join(", ")}.` : "No field a stream can carry.";
    const left = sstSchema && sstSchema.left.length ? ` Left out, as a stream cannot carry their type: ${sstSchema.left.join(", ")}.` : "";
    $("sstFields").textContent = line + left;
    const choices = S().trackChoices(fields);
    $("sstTrack").innerHTML = choices.length
      ? choices.map(n => `<option value="${sstEscape(n)}"${sstSchema && n === sstSchema.trackIdField ? " selected" : ""}>${sstEscape(n)}</option>`).join("")
      : `<option value="">No text or whole-number field</option>`;
    $("sstLatestRow").hidden = !sstLayer;
    if (!sstLayer) $("sstLatest").checked = false;
  }

  async function sstFromChanged() {
    const value = $("sstFrom").value;
    sstSay("");
    if (value.startsWith("template:")) {
      $("sstLayerRow").hidden = true;
      sstUseTemplate(value.slice("template:".length));
      return;
    }
    $("sstLayerRow").hidden = false;
    sstSchema = null;
    sstLayer = null;
    sstShowSchema();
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

  async function sstCreate(button) {
    if (!sstSchema) {
      sstSay("Choose a template or a layer.", true);
      $("sstFrom").focus();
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
      if (!body.title) {
        // Said under the field it is about, and read with it (UX review 2026-12-08, m10).
        $("sstTitleSays").textContent = said[0];
        $("sstTitleSays").hidden = false;
        $("sstTitle").setAttribute("aria-invalid", "true");
        sstFocusTitle();
      } else {
        sstSay(said[0], true);
      }
      return;
    }
    button.disabled = true;
    sstSay("Creating…");
    try {
      const response = await fetch("/content/streams", {
        method: "POST", headers: { ...sstHeaders(), "Content-Type": "application/json" }, body: JSON.stringify(body),
      });
      const answer = await response.json().catch(() => null);
      if (!response.ok || !answer || answer.error || !answer.id) {
        const error = answer && answer.error;
        throw new Error((error && [error.message, ...(error.details || [])].join(" ")) || `${response.status}`);
      }
      location.assign(`/studio/stream.html?id=${encodeURIComponent(answer.id)}`);
    } catch (e) {
      sstSay(`The stream was not created: ${String(e.message).replace(/\.+$/, "")}.`, true);
      button.disabled = false;
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindStream, #sstBack, #sstCancel, #sstCreate") : null;
    if (!t) return;
    if (t.id === "kindStream") sstDraw();
    else if (t.id === "sstBack") {
      // The New item dialog's first screen, which console.js draws.
      if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } // eslint-disable-line no-undef
    } else if (t.id === "sstCancel") $("addItem").close();
    else if (t.id === "sstCreate") sstCreate(t);
  });
})();
