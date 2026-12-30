/*
  What a stream does with what it receives — ADR-381: the panel's Processing and Alerts, and the dialog that sets them.

  Only the stream's owner and an administrator have it: `GET /content/streams/{id}/rules` says who, and for anybody else the
  panel stays as it was. The part with no page in it is stream-rules-core.js (GraticulaStreamRules).
*/
(function () {
  "use strict";

  const R = window.GraticulaStreamRules;
  const $ = id => document.getElementById(id);
  const ID = (new URLSearchParams(location.search).get("id") || "").trim();
  const RULES = `/content/streams/${encodeURIComponent(ID)}/rules`;
  const esc = text => String(text ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
  const time = ms => new Date(ms).toLocaleTimeString();

  let srNow = null;          // the server's answer: rules, version, status, definition, which secrets there are
  let srBusy = false;
  let srStart = "";          // the form as it was opened, to know whether it was changed
  let srRow = 0;             // numbers the rows' ids
  let srAlertsShown = 5;
  let srFound = [];          // the values the last try found
  let srMade = [];           // layers made by a save that was then refused
  let srUnsaved = null;      // an address the New dialog could not save, to fill the form with

  const LOST = "The server could not be reached. Your changes are still here; try again.";

  function srHeaders(json) {
    let token = null;
    try { token = sessionStorage.getItem("gis-token"); } catch { /* private mode */ }
    return { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}), ...(json ? { "Content-Type": "application/json" } : {}) };
  }

  async function srJson(url, options = {}) {
    let response;
    try { response = await fetch(url, { headers: srHeaders(!!options.body), cache: "no-store", ...options }); } catch { throw new Error(LOST); }
    const body = response.status === 204 ? {} : await response.json().catch(() => null);
    if (!response.ok || !body || body.error) {
      const error = new Error((body && body.error && body.error.message) || `The server answered ${response.status}.`);
      error.status = response.status;
      error.at = body && body.error;
      throw error;
    }
    return body;
  }

  // ------------------------------------------------------------------------------------------------------ the panel

  async function srLoad() {
    try {
      srNow = await srJson(RULES);
    } catch (e) {
      // Not this reader's to see; a failure of the server's is said where there was something to lose.
      if (srNow && ![401, 403, 404].includes(e.status)) return;
      $("srPart").hidden = true;
      return;
    }
    $("srPart").hidden = false;
    srDrawPanel();
    await srLoadAlerts();
  }

  function srDrawPanel() {
    const said = R.summary(srNow.rules);
    $("srSummary").innerHTML = said.map(s => `<li>${esc(s)}</li>`).join("");
    $("srNone").hidden = said.length > 0;
    $("srOpen").textContent = said.length ? "Change processing" : "Set up processing";
    const feed = R.feedSays(srNow.rules.feed, srNow.status, time);
    $("srFeed").hidden = !feed;
    if (feed) srPut($("srFeed"), feed.text, feed.why);
    $("srFeed").classList.toggle("bad", !!(feed && feed.bad));
    const problem = srNow.status && srNow.status.problem;
    $("srProblem").hidden = !problem;
    $("srProblem").textContent = problem || "";
  }

  async function srLoadAlerts() {
    const wanted = (srNow.rules.alerts || []).length > 0;
    $("srAlerts").hidden = !wanted;
    if (!wanted) return;
    let answer;
    try { answer = await srJson(`/content/streams/${encodeURIComponent(ID)}/alerts?num=${Math.max(50, srAlertsShown)}`); } catch { return; }
    const failing = R.failing(answer.alerts).map(f => `<li class="bad"><b translate="no">${esc(f.name)}</b> <span>${f.given ? "Deliveries fail." : "Deliveries fail; they are tried again."}</span>${f.why ? `<span class="srWhy">${esc(f.why)}</span>` : ""}</li>`).join("");
    if ($("srFailing").dataset.rows !== failing) { $("srFailing").dataset.rows = failing; $("srFailing").innerHTML = failing; }
    $("srFailing").hidden = !failing;
    $("srAlertsNone").hidden = answer.alerts.length > 0;
    $("srAlertsMore").hidden = srAlertsShown >= 500 || !(answer.more || answer.alerts.length > srAlertsShown);
    const rows = answer.alerts.slice(0, srAlertsShown).map(a => {
      const when = new Date(a.raisedAt);
      const today = when.toDateString() === new Date().toDateString();
      const sent = a.delivery === "failed" ? "Not delivered." : a.delivery === "waiting" && a.attempts ? "Not delivered yet." : "";
      return `<li><b translate="no">${esc(a.name)}</b> <time datetime="${when.toISOString()}">${esc(today ? when.toLocaleTimeString() : when.toLocaleString())}</time>
        <span>${esc(R.alertSays(a))}</span>${sent ? `<span class="srWhy">${sent}</span>` : ""}</li>`;
    }).join("");
    if ($("srAlertList").dataset.rows !== rows) { $("srAlertList").dataset.rows = rows; $("srAlertList").innerHTML = rows; }
  }

  // ------------------------------------------------------------------------------------------------------ layers

  let srServices = null;            // [{ name, … }] once listed
  const srDocs = new Map();         // service → its layers' documents

  async function srListServices() {
    if (srServices) return srServices;
    const top = await srJson("/rest/services?f=json");
    const folders = await Promise.all((top.folders || []).map(f => srJson(`/rest/services/${encodeURIComponent(f)}?f=json`).catch(() => ({ services: [] }))));
    srServices = [top, ...folders].flatMap(l => l.services || []).filter(s => s.type === "FeatureServer").map(s => s.name).sort((a, b) => R.shown(a).localeCompare(R.shown(b)));
    return srServices;
  }

  async function srLayersOf(service) {
    if (!srDocs.has(service)) {
      const at = `/rest/services/${service.split("/").map(encodeURIComponent).join("/")}/FeatureServer`;
      const answer = await srJson(`${at}/layers?f=json`);
      srDocs.set(service, [...(answer.layers || []), ...(answer.tables || [])]);
    }
    return srDocs.get(service);
  }

  /** A layer picker: a service, one of its layers when it has several that fit, and — for polygons — one of its fields. */
  function srPicker(kind, chosen, field, label, fieldLabel, optional) {
    const n = ++srRow;
    return `<div class="srPick" data-kind="${kind}" data-service="${esc(chosen ? chosen.service : "")}" data-layer="${chosen ? chosen.layer : ""}" data-from="${esc(field || "")}">
      <div class="srField"><label for="srS${n}">${label}</label>
        <select id="srS${n}" data-f="service" data-none="${optional ? "None" : "Choose a layer"}"><option value="${esc(chosen ? chosen.service : "")}">Loading the layers…</option></select>
        <p class="srBad" id="srS${n}e" hidden></p></div>
      <div class="srField" data-which hidden><label for="srL${n}">Which of its layers</label><select id="srL${n}" data-f="layer"></select></div>
      ${fieldLabel ? `<div class="srField" data-fields hidden><label for="srF${n}">${fieldLabel}</label><select id="srF${n}" data-f="from"></select><p class="srBad" id="srF${n}e" hidden></p></div>` : ""}
      ${kind === "row" ? `<p class="srMake"><button type="button" class="quiet" data-make>Make a new layer for this</button> <span role="status" class="srHint"></span></p>` : ""}</div>`;
  }

  async function srFillPicker(pick) {
    const service = pick.querySelector('[data-f="service"]');
    let names;
    try {
      names = await srListServices();
    } catch (e) {
      service.innerHTML = `<option value="${esc(pick.dataset.service)}">The layers could not be listed</option>`;
      return;
    }
    const held = pick.dataset.service;
    const all = pick.dataset.kind === "row" ? names.filter(n => n.startsWith("hosted/")) : names;
    service.innerHTML = `<option value="">${esc(service.dataset.none)}</option>`
      + (R.pending(held) ? `<option value="${esc(held)}">${esc(`New layer: ${held.slice(1)}`)}</option>` : held && !all.includes(held) ? `<option value="${esc(held)}" translate="no">${esc(R.shown(held))}</option>` : "")
      + all.map(n => `<option value="${esc(n)}" translate="no">${esc(R.shown(n))}</option>`).join("");
    service.value = held;
    await srFillLayers(pick);
  }

  async function srFillLayers(pick) {
    const service = pick.querySelector('[data-f="service"]'), layer = pick.querySelector('[data-f="layer"]'), from = pick.querySelector('[data-f="from"]');
    const which = pick.querySelector("[data-which]"), fields = pick.querySelector("[data-fields]");
    const asked = service.value;
    which.hidden = true;
    if (fields) fields.hidden = true;
    srBadField(service, "");
    if (pick.dataset.kind === "row") srPut(pick.querySelector('.srMake [role="status"]'), R.pending(asked) ? "It is made when you save." : "");
    if (!asked || R.pending(asked)) { layer.innerHTML = ""; return; }
    let docs;
    try { docs = await srLayersOf(asked); } catch (e) { srBadField(service, "This service could not be read.", e.message); return; }
    if (service.value !== asked) return;
    const shape = srNow.definition.geometryType;
    const fit = docs.filter(l => pick.dataset.kind === "row" ? !l.geometryType || l.geometryType === shape : l.geometryType === "esriGeometryPolygon");
    if (!fit.length) {
      layer.innerHTML = "";
      srBadField(service, pick.dataset.kind === "row" ? "This service has no layer for the stream's kind of shape." : "This service has no polygon layer.");
      return;
    }
    layer.innerHTML = fit.map(l => `<option value="${l.id}" translate="no">${esc(l.name)}</option>`).join("");
    if (fit.some(l => String(l.id) === pick.dataset.layer)) layer.value = pick.dataset.layer;
    which.hidden = fit.length < 2;
    if (from) srFillFields(pick, fit);
  }

  function srFillFields(pick, docs) {
    const from = pick.querySelector('[data-f="from"]');
    const doc = docs.find(l => String(l.id) === pick.querySelector('[data-f="layer"]').value);
    const own = (doc && doc.fields || []).filter(f => !["esriFieldTypeGeometry", "esriFieldTypeBlob", "esriFieldTypeRaster"].includes(f.type));
    const held = pick.dataset.from || (doc && doc.displayField) || "";
    from.innerHTML = own.map(f => `<option value="${esc(f.name)}" translate="no">${esc(f.alias || f.name)}</option>`).join("");
    if (own.some(f => f.name === held)) from.value = held;
    pick.querySelector("[data-fields]").hidden = pick.dataset.nofield === "yes" || !own.length;
  }

  const srChosen = pick => {
    const service = pick.querySelector('[data-f="service"]').value, layer = pick.querySelector('[data-f="layer"]').value;
    // Until its layers have been read, a picker holds what it was given.
    if (!service) return null;
    return { service, layer: Number(layer !== "" ? layer : service === pick.dataset.service ? pick.dataset.layer : 0) };
  };

  // ------------------------------------------------------------------------------------------------------ the form

  const srInput = (name, label, value, more = "", hint = "") => {
    const n = ++srRow;
    const own = (more.includes("autocomplete=") ? "" : 'autocomplete="off" ') + (more.includes('translate="no"') ? 'dir="ltr" ' : "");
    return `<div class="srField"><label for="srI${n}">${label}</label><input id="srI${n}" data-f="${name}" value="${esc(value)}" spellcheck="false" ${own}${more} aria-describedby="srI${n}e${hint ? ` srI${n}h` : ""}">
      ${hint ? `<p class="srHint" id="srI${n}h">${hint}</p>` : ""}<p class="srBad" id="srI${n}e" hidden></p></div>`;
  };

  const srSelect = (name, label, value, options, more = "") => {
    const n = ++srRow;
    return `<div class="srField" ${more}><label for="srI${n}">${label}</label><select id="srI${n}" data-f="${name}">${options.map(([v, t]) => `<option value="${v}"${v === value ? " selected" : ""}>${t}</option>`).join("")}</select></div>`;
  };

  const srPart = (key, title, on, body) => `<details class="srSection" data-part="${key}"${on ? " open" : ""}><summary><span>${title}</span><span class="srOn"${on ? "" : " hidden"}>On</span></summary><div class="srBody">${body}</div></details>`;

  /** What there is to say of a secret that is kept, and the way to have none; with a button that is undone until saving. */
  const srKept = (name, set) => set ? `<p class="srKept" data-kept="${name}"><span role="status">A secret is kept.</span> <button type="button" class="quiet" data-forget>Remove the secret</button></p>` : "";

  const srNumber = value => value === undefined || value === null || value === 0 ? "" : value;

  function srFeedForm(feed) {
    const every = R.span(feed ? feed.everySeconds : 60);
    const own = srNow.definition.fields;
    const map = (feed && feed.map) || {};
    const mapped = name => map[name] || map[Object.keys(map).find(k => k.toLowerCase() === name.toLowerCase())] || "";
    const advanced = feed && (feed.path || feed.xField || feed.wkid || (feed.format && feed.format !== "auto"));
    return `<p class="srHint">The server reads the address itself and sends what it finds on as the stream's observations.</p>
      ${srInput("url", "Web address", feed ? feed.url : "", 'type="text" inputmode="url" maxlength="2048" translate="no"',
        "An https:// address is read every so often; a wss:// address stays open. Leave it empty to read nothing.")}
      <div class="srLine" data-page>${srInput("every", "Read it every", every.n, 'type="number" min="1" step="any"')}
        ${srSelect("unit", "Unit of time", every.unit, [["seconds", "seconds"], ["minutes", "minutes"], ["hours", "hours"]])}</div>
      <div data-socket>${srInput("message", "Message to send once connected", feed && feed.message, 'type="text" maxlength="4000" translate="no"',
        "Some services want one before they send anything. {secret} is replaced with the secret.")}</div>
      <details class="srMore"${feed && (feed.headerName || srNow.feedSecretSet) ? " open" : ""}><summary>Key or password</summary><div>
        ${srInput("secret", srNow.feedSecretSet ? "New secret" : "Secret", "", 'type="password" maxlength="2000" autocomplete="new-password"',
          "Kept encrypted and never shown again. Sent in the header below, or where the address says {secret}.")}
        ${srKept("secret", srNow.feedSecretSet)}
        ${srInput("header", "Header to send it in", feed && feed.headerName, 'type="text" maxlength="100" translate="no"', "X-Api-Key and Authorization are the usual ones.")}
      </div></details>
      <details class="srMore"${advanced ? " open" : ""}><summary>How the answer is written</summary><div>
        ${srSelect("format", "Format", (feed && feed.format) || "auto", [["auto", "Find out"], ["json", "JSON"], ["geojson", "GeoJSON"], ["features", "Esri features"], ["csv", "Comma-separated values"], ["rss", "RSS or Atom"]])}
        ${srInput("path", "Where the list is", feed && feed.path, 'type="text" maxlength="200" translate="no"', "Only for JSON with more than one list: the names on the way to it with dots, as in data.vehicles.")}
        <div class="srLine">${srInput("xField", "Longitude or x", feed && feed.xField, 'type="text" maxlength="200" list="srFoundNames" translate="no"')}
        ${srInput("yField", "Latitude or y", feed && feed.yField, 'type="text" maxlength="200" list="srFoundNames" translate="no"')}
        ${srInput("wkid", "Reference (WKID)", feed && feed.wkid, 'type="number" min="1"')}</div>
        <p class="srHint">Leave these empty when the answer has geometries, or names like lon and lat. Without a reference, 4326 is meant.</p>
      </div></details>
      <details class="srMore"${Object.keys(map).length ? " open" : ""}><summary>Which value goes in which field</summary><div>
        <p class="srHint">A field left empty takes the value of its own name.</p>
        <div class="srMap">${own.map(f => { const n = ++srRow; return `<label for="srI${n}" translate="no">${esc(f.name)}</label><input id="srI${n}" type="text" data-map="${esc(f.name)}" value="${esc(mapped(f.name))}" list="srFoundNames" autocomplete="off" spellcheck="false" dir="ltr" translate="no">`; }).join("")}</div>
      </div></details>
      <p><button type="button" id="srTry">Read it now</button></p>
      <div id="srTried" role="status" aria-live="polite"></div>`;
  }

  const srCompute = (name, label, on) => `<label class="srCheck"><input type="checkbox" data-c="${name}"${on ? " checked" : ""}><span>${label}</span></label>`;

  function srMotionForm(motion) {
    const m = motion || {};
    return `<p class="srHint">Computed from each track's last observation. A speed or a heading the observation already has is kept. A field the stream does not have is added to it.</p>
      ${srCompute("speed", "Compute the speed", !!m.speed)}
      <div class="srLine" data-computed="speed">${srInput("speed", "Write the speed to", m.speed || "speed", 'type="text" maxlength="64" list="srNames" translate="no"')}
      ${srSelect("unit", "Unit of speed", m.unit || "kmh", [["kmh", "km/h"], ["mph", "mph"], ["ms", "m/s"], ["knots", "knots"]])}</div>
      ${srCompute("heading", "Compute the heading", !!m.heading)}
      <div class="srLine" data-computed="heading">${srInput("heading", "Write the heading to", m.heading || "heading", 'type="text" maxlength="64" list="srNames" translate="no"', "Degrees clockwise from north.")}</div>
      ${srCompute("distance", "Compute the distance", !!m.distance)}
      <div class="srLine" data-computed="distance">${srInput("distance", "Write the distance to", m.distance || "distance", 'type="text" maxlength="64" list="srNames" translate="no"', "Metres since the last observation.")}</div>`;
  }

  const srRemove = label => `<button type="button" class="quiet srRemove" data-remove>${label}</button>`;

  const srTagRow = tag => `<fieldset class="srRow" data-row="tags"><legend>Place to look up</legend>
    ${srPicker("area", tag && tag.layer, tag && tag.from, "Polygon layer", "Take this field")}
    ${srInput("field", "Write it to", tag && tag.field, 'type="text" maxlength="64" list="srNames" translate="no"', "A field of the stream, or a new one's name.")}
    ${srRemove("Remove this place")}</fieldset>`;

  const srCalculationRow = c => `<fieldset class="srRow" data-row="calculate"><legend>Computed field</legend>
    ${srInput("field", "Field", c && c.field, 'type="text" maxlength="64" list="srNames" translate="no"')}
    ${srInput("expression", "Expression", c && c.expression, `type="text" maxlength="1000" translate="no"`, srFor(true))}
    ${srRemove("Remove this field")}</fieldset>`;

  function srAlertRow(alert) {
    const a = alert || { when: "match" };
    return `<fieldset class="srRow" data-row="alerts"><legend>Alert</legend>
      ${srInput("name", "Name", a.name, 'type="text" maxlength="100"')}
      ${srSelect("when", "Raise it when", a.when, R.KINDS)}
      <div data-ask="area">${srPicker("area", a.area, a.areaName, "Area layer", "Name the area by")}</div>
      <div class="srLine"><div data-ask="minutes">${srInput("minutes", "For at least (minutes)", srNumber(a.minutes), 'type="number" min="0" step="any"')}</div>
      <div data-ask="metres">${srInput("metres", "Moving less than (metres)", srNumber(a.metres) || 50, 'type="number" min="0" step="any"')}</div></div>
      <div data-ask="where">${srInput("where", a.when === "match" ? "Condition" : "Only when (optional)", a.where, `type="text" maxlength="1000" translate="no"`, srFor(false))}</div>
      ${srInput("quiet", "Then say nothing of the same track for (minutes)", srNumber(a.quietMinutes), 'type="number" min="0" step="any"')}
      ${srInput("webhook", "Send it to an address (optional)", a.webhook, 'type="text" inputmode="url" maxlength="2048" translate="no"', "An https:// address. Each alert is POSTed there as JSON, and tried again when it is not taken.")}
      ${srPicker("row", a.layer, null, "Write it to a hosted layer (optional)", null, true)}
      ${srRemove("Remove this alert")}</fieldset>`;
  }

  const srFor = expression => `For example: <code dir="ltr" translate="no">${esc(srExample(expression))}</code>`;

  /** An example with one of this stream's own numbers in it. */
  function srExample(expression) {
    const number = srNow.definition.fields.find(f => ["esriFieldTypeDouble", "esriFieldTypeSingle", "esriFieldTypeInteger", "esriFieldTypeSmallInteger"].includes(f.type) && f.name !== srNow.definition.trackIdField);
    return number ? (expression ? `${number.name} * 0.621` : `${number.name} > 80`) : (expression ? `upper(${srNow.definition.trackIdField})` : `${srNow.definition.trackIdField} = '17'`);
  }

  function srDraw() {
    const r = srNow.rules;
    const rows = (key, list, row, add) => `<div data-rows="${key}">${(list || []).map(row).join("")}</div><p><button type="button" data-add="${key}">${add}</button></p>`;
    $("srForm").innerHTML = [
      srPart("feed", "Read from an address", !!r.feed, srFeedForm(r.feed)),
      srPart("motion", "Speed and heading", !!r.motion, srMotionForm(r.motion)),
      srPart("tags", "Look up a place", (r.tags || []).length > 0, `<p class="srHint">Each observation is given a value of the polygon it is in.</p>${rows("tags", r.tags, srTagRow, "Add a place")}`),
      srPart("calculate", "Computed fields", (r.calculate || []).length > 0, `<p class="srHint">Computed for each observation, in this order. A field the stream does not have is added to it.</p>${rows("calculate", r.calculate, srCalculationRow, "Add a computed field")}`),
      srPart("keep", "Keep only some observations", !!r.keep, `${srInput("keep", "Keep an observation when", r.keep, `type="text" maxlength="2000" translate="no"`, `<span>Fields computed above can be used. The rest are not sent to anybody.</span> <span>${srFor(false)}</span>`)}`),
      srPart("alerts", "Alerts", (r.alerts || []).length > 0, `${rows("alerts", r.alerts, srAlertRow, "Add an alert")}
        <div id="srSigning">${srInput("signing", srNow.webhookSecretSet ? "New secret to sign the deliveries with (optional)" : "Secret to sign the deliveries with (optional)", "", 'type="password" maxlength="2000" autocomplete="new-password"', "The receiver checks the x-esriHook-Signature header with it.")}${srKept("signing", srNow.webhookSecretSet)}</div>`),
      srPart("history", "Keep a history", !!r.history, `<p class="srHint">Every observation is written to a hosted layer as a row of its own.</p>
        ${srPicker("row", r.history && r.history.layer, null, "Hosted layer", null, true)}
        ${srNow.definition.startTimeField ? srInput("days", "Delete rows older than (days)", r.history && r.history.days || "", 'type="number" min="1" max="36500" step="1"', "Leave it empty to keep them all.") : `<p class="srHint">The stream has no time field, so rows are kept until you delete them.</p>`}`),
    ].join("");
    $("srNames").innerHTML = srNow.definition.fields.map(f => `<option value="${esc(f.name)}">`).join("");
    srAsk();
    for (const pick of $("srForm").querySelectorAll(".srPick")) srFillPicker(pick);
  }

  /** Shows what each alert and the feed need for what is chosen, and marks the parts that are on. */
  function srAsk() {
    for (const row of $("srForm").querySelectorAll('[data-row="alerts"]')) {
      const wants = R.asks(srValue(row, "when"));
      for (const box of row.querySelectorAll("[data-ask]")) box.hidden = !wants[box.dataset.ask];
      const pick = row.querySelector('[data-ask="area"] .srPick');
      pick.dataset.nofield = wants.areaName ? "no" : "yes";
      const fields = pick.querySelector("[data-fields]");
      fields.hidden = !wants.areaName || !fields.querySelector("select").options.length;
      const label = row.querySelector('[data-f="where"]').previousElementSibling, said = wants.needsWhere ? "Condition" : "Only when (optional)";
      if (label.textContent !== said) label.textContent = said;
    }
    for (const box of srSection("motion").querySelectorAll("[data-computed]")) box.hidden = !srSection("motion").querySelector(`[data-c="${box.dataset.computed}"]`).checked;
    const feed = srSection("feed"), url = srValue(feed, "url"), socket = R.isSocket(url);
    feed.querySelector("[data-page]").hidden = socket;
    feed.querySelector("[data-socket]").hidden = !socket;
    $("srSigning").hidden = !$("srForm").querySelector('[data-row="alerts"]');
    const rules = srRead();
    const on = { feed: !!rules.feed, motion: !!rules.motion, tags: !!rules.tags, calculate: !!rules.calculate, keep: !!rules.keep, alerts: !!rules.alerts, history: !!rules.history };
    for (const key of Object.keys(on)) srSection(key).querySelector(".srOn").hidden = !on[key];
  }

  const srSection = key => $("srForm").querySelector(`[data-part="${key}"]`);
  const srValue = (box, name) => { const at = box.querySelector(`[data-f="${name}"]`); return at ? at.value.trim() : ""; };
  const srFigure = text => text === "" ? undefined : Number(text);
  const srSome = object => Object.fromEntries(Object.entries(object).filter(([, v]) => v !== "" && v !== undefined && v !== null));

  /** The form as rules. */
  function srRead() {
    const rules = {};
    const feed = srSection("feed"), url = srValue(feed, "url");
    if (url) {
      const socket = R.isSocket(url);
      const map = {};
      for (const input of feed.querySelectorAll("[data-map]")) if (input.value.trim()) map[input.dataset.map] = input.value.trim();
      rules.feed = srSome({ url, everySeconds: socket ? 60 : R.seconds(srValue(feed, "every") || 0, srValue(feed, "unit")), format: srValue(feed, "format"), path: srValue(feed, "path"),
        xField: srValue(feed, "xField"), yField: srValue(feed, "yField"), wkid: srFigure(srValue(feed, "wkid")), headerName: srValue(feed, "header"), message: socket ? srValue(feed, "message") : "", map });
    }
    const motion = srSection("motion");
    // A box that is ticked with its field left empty writes to the field of its own name.
    const moves = srSome(Object.fromEntries(["speed", "heading", "distance"].map(k => [k, motion.querySelector(`[data-c="${k}"]`).checked ? srValue(motion, k) || k : ""])));
    if (Object.keys(moves).length) rules.motion = { ...moves, unit: srValue(motion, "unit") };
    const rows = key => [...$("srForm").querySelectorAll(`[data-row="${key}"]`)];
    const tags = rows("tags").map(row => { const pick = row.querySelector(".srPick"); return srSome({ layer: srChosen(pick), from: srValue(pick, "from") || pick.dataset.from, field: srValue(row, "field") }); });
    if (tags.length) rules.tags = tags;
    const calculate = rows("calculate").map(row => ({ field: srValue(row, "field"), expression: srValue(row, "expression") }));
    if (calculate.length) rules.calculate = calculate;
    if (srValue(srSection("keep"), "keep")) rules.keep = srValue(srSection("keep"), "keep");
    const alerts = rows("alerts").map(row => {
      const when = srValue(row, "when"), wants = R.asks(when), area = row.querySelector('[data-ask="area"] .srPick'), to = row.querySelector('.srPick[data-kind="row"]');
      return srSome({ name: srValue(row, "name"), when, where: wants.where ? srValue(row, "where") : "", area: wants.area ? srChosen(area) : null,
        areaName: wants.areaName && srChosen(area) ? srValue(area, "from") || area.dataset.from : "", minutes: wants.minutes ? srFigure(srValue(row, "minutes")) : undefined,
        metres: wants.metres ? srFigure(srValue(row, "metres")) : undefined, quietMinutes: srFigure(srValue(row, "quiet")), webhook: srValue(row, "webhook"), layer: srChosen(to) });
    });
    if (alerts.length) rules.alerts = alerts;
    const history = srSection("history"), kept = srChosen(history.querySelector(".srPick")), days = srFigure(srValue(history, "days"));
    if (kept || days !== undefined) rules.history = srSome({ layer: kept, days });
    return rules;
  }

  // ------------------------------------------------------------------------------------------------------ what is wrong

  function srBadField(input, text, why) {
    const said = $(`${input.id}e`);
    if (text) input.setAttribute("aria-invalid", "true"); else input.removeAttribute("aria-invalid");
    if (!said) return;
    srPut(said, text, why);
    said.hidden = !text;
    if (input.tagName === "SELECT") { if (text) input.setAttribute("aria-describedby", said.id); else input.removeAttribute("aria-describedby"); }
  }

  /** What is said and why, a node each: the page's sentence and the server's are translated apart from each other. */
  const srTwo = (text, why) => `<span>${esc(text)}</span>${why ? ` <span>${esc(why)}</span>` : ""}`;

  /** The same into an element, which is left alone when it already says it, so a live region does not say it twice. */
  function srPut(element, text, why) {
    const key = `${text}\n${why || ""}`;
    if (element.dataset.said === key && element.textContent) return;
    element.dataset.said = key;
    element.innerHTML = text ? srTwo(text, why) : "";
  }

  function srSay(text, bad, why) {
    srPut($("srSays"), text, why);
    $("srSays").classList.toggle("bad", !!bad);
  }

  /** The form's field a part, a row and a name mean, or null. */
  function srField(part, row, name) {
    const section = srSection(part);
    const box = !section ? null : row === null || row === undefined ? section : section.querySelectorAll("[data-row]")[row];
    if (!box || !name) return null;
    return name === "to" || (part === "history" && name === "service") ? box.querySelector('.srPick[data-kind="row"] [data-f="service"]') : box.querySelector(`[data-f="${name}"]`);
  }

  /** Marks a field with what is wrong, with the sections it is in open. */
  function srMark(input, text, why) {
    for (let d = input.closest("details"); d; d = d.parentElement.closest("details")) d.open = true;
    srBadField(input, text, why);
  }

  /** To a field, with what is said under it in view: the browser scrolls to the field alone. */
  function srGo(input) {
    input.focus({ preventScroll: true });
    (input.closest(".srField") || input).scrollIntoView({ block: "center" });
  }

  /** What the server refused, at the field it is about when it says which; false when it does not. */
  function srRefused(e) {
    const at = e.at || {};
    const input = at.part ? srField(at.part, at.row, at.field) : null;
    if (!input) {
      const section = at.part && srSection(at.part);
      if (section) { section.open = true; section.scrollIntoView({ block: "start" }); }
      return false;
    }
    srMark(input, e.message);
    srGo(input);
    return true;
  }

  /** Marks what is missing and goes to the first; true when nothing is. */
  function srComplete(rules, only) {
    for (const input of $("srForm").querySelectorAll("[aria-invalid]")) srBadField(input, "");
    const missing = R.missing(rules).filter(m => !only || only === m.part);
    let first = null;
    for (const m of missing) {
      const input = srField(m.part, m.row, m.field);
      if (!input) continue;
      srMark(input, m.text);
      first = first || input;
    }
    if (first) { srSay("Something is missing or cannot be used. It is marked in the form.", true); srGo(first); }
    return !first;
  }

  /** A secret as it is sent: the one typed, empty to have none, null to keep the one there is. */
  const srSecret = (box, name) => {
    const typed = box.querySelector(`[data-f="${name}"]`).value.trim(), kept = box.querySelector(`[data-kept="${name}"]`);
    return typed || (kept && kept.dataset.gone === "yes" ? "" : null);
  };
  const srSecrets = () => ({ feedSecret: srSecret(srSection("feed"), "secret"), webhookSecret: srSecret($("srSigning"), "signing") });

  function srForget(button) {
    const kept = button.closest("[data-kept]"), gone = kept.dataset.gone !== "yes";
    kept.dataset.gone = gone ? "yes" : "no";
    kept.querySelector("span").textContent = gone ? "The secret is removed when you save." : "A secret is kept.";
    button.textContent = gone ? "Keep the secret" : "Remove the secret";
  }

  // ------------------------------------------------------------------------------------------------------ acts

  function srBusyWith(button, text) {
    srBusy = true;
    button.setAttribute("aria-disabled", "true");
    srSay(text);
    return () => { srBusy = false; button.removeAttribute("aria-disabled"); };
  }

  async function srTry(button) {
    if (srBusy) return;
    const rules = srRead();
    if (!rules.feed) { srBadField(srSection("feed").querySelector('[data-f="url"]'), "Enter an address."); srSection("feed").querySelector('[data-f="url"]').focus(); return; }
    if (!srComplete({ feed: rules.feed })) return;
    const done = srBusyWith(button, "");
    $("srTried").innerHTML = `<p>${R.isSocket(rules.feed.url) ? "Listening for up to 10 seconds…" : "Reading the address…"}</p>`;
    try {
      const got = await srJson("/content/streams/try-feed", { method: "POST", body: JSON.stringify({ feed: rules.feed, feedSecret: srSecrets().feedSecret, stream: ID }) });
      srFound = got.fields.map(f => f.from).concat([got.xField, got.yField].filter(Boolean));
      $("srFoundNames").innerHTML = srFound.map(n => `<option value="${esc(n)}">`).join("");
      const first = got.sample && got.sample[0];
      const values = first ? Object.entries(first.attributes).filter(([k]) => k !== "objectid") : [];
      const dates = new Set(srNow.definition.fields.filter(f => f.type === "esriFieldTypeDate").map(f => f.name));
      $("srTried").innerHTML = (got.count === 0 ? "<p>The address answered, and its list is empty.</p>"
        : got.skipped === 0 ? `<p>Every entry fits the stream. Entries: ${got.count}.</p>`
          : got.accepted === 0 ? `<p class="bad">${srTwo("No entry fits the stream.", got.reason)}</p>`
            : `<p>${srTwo(`Entries that fit the stream: ${got.accepted}. Left out: ${got.skipped}.`, got.reason)}</p>`)
        + (first ? `<p>The first one, as the stream would send it:</p><dl class="srSample">${values.map(([k, v]) => `<div><dt translate="no">${esc(k)}</dt><dd translate="no">${v === null ? "–" : esc(dates.has(k) ? new Date(v).toLocaleString() : v)}</dd></div>`).join("")}</dl>` : "")
        + (srFound.length ? `<p>Values in the answer: <span translate="no">${esc(srFound.join(", "))}</span></p>` : "");
    } catch (e) {
      $("srTried").innerHTML = `<p class="bad">${esc(e.message)}</p>`;
      srRefused(e);
    }
    done();
  }

  /** Chooses a layer that saving makes: until then nothing is made, so Cancel leaves nothing behind. */
  async function srMake(button) {
    const pick = button.closest(".srPick"), said = pick.querySelector('.srMake [role="status"]');
    const forAlert = !!button.closest('[data-row="alerts"]');
    let taken;
    try { taken = await srListServices(); } catch (e) { srPut(said, "The layers could not be listed.", e.message); return; }
    const waiting = [...$("srForm").querySelectorAll('.srPick[data-kind="row"]')].filter(p => p !== pick).map(p => srValue(p, "service")).filter(R.pending).map(v => v.slice(1));
    Object.assign(pick.dataset, { service: R.PENDING + R.layerName($("svTitle").textContent, forAlert ? "alerts" : "history", taken.concat(waiting)), layer: "0" });
    await srFillPicker(pick);
    srAsk();
  }

  /** Makes the layers the form waits for, with the stream's fields as they are about to be saved, and names them in the rules. */
  async function srMakeWaiting(rules) {
    const picks = [...$("srForm").querySelectorAll('.srPick[data-kind="row"]')].filter(p => R.pending(srValue(p, "service")));
    if (!picks.length) return rules;
    // Asked first without them: a layer is not made for rules the server would refuse.
    const without = { ...rules, alerts: (rules.alerts || []).map(a => a.layer && R.pending(a.layer.service) ? { ...a, layer: undefined } : a) };
    if (rules.history && R.pending(rules.history.layer.service)) delete without.history;
    const { definition } = await srJson(RULES, { method: "PUT", body: JSON.stringify({ rules: without, ...srSecrets(), check: true }) });
    const user = (await srJson("/sharing/rest/community/self?f=json")).username;
    // Listed again: a name that was free when it was chosen may have been taken since.
    srServices = null;
    await srListServices();
    for (const pick of picks) {
      const chosen = srValue(pick, "service").slice(1), taken = srServices.some(s => R.shown(s).toLowerCase() === chosen.toLowerCase());
      const name = taken ? R.layerName(chosen, "2", srServices) : chosen, forAlert = !!pick.closest('[data-row="alerts"]');
      const made = await srJson(`/sharing/rest/content/users/${encodeURIComponent(user)}/createService`, {
        method: "POST", headers: { ...srHeaders(false), "Content-Type": "application/x-www-form-urlencoded" },
        body: new URLSearchParams({ f: "json", outputType: "featureService", createParameters: JSON.stringify(R.newLayer(name, definition, forAlert)) }).toString() });
      const service = `hosted/${made.name || name}`;
      srServices.push(service);
      srMade.push(made.name || name);
      Object.assign(pick.dataset, { service, layer: "0" });
      await srFillPicker(pick);
    }
    return srRead();
  }

  async function srSave(button) {
    if (srBusy) return;
    let rules = srRead();
    if (!srComplete(rules)) return;
    const done = srBusyWith(button, "Saving…");
    try {
      const fields = srNow.definition.fields.length;
      rules = await srMakeWaiting(rules);
      srNow = await srJson(RULES, { method: "PUT", body: JSON.stringify({ rules, ...srSecrets(), version: srNow.version }) });
      done();
      srStart = null;
      srMade = [];
      srUnsaved = null;
      $("srDialog").close();
      srDrawPanel();
      $("srSaid").textContent = srNow.definition.fields.length > fields ? "Saved. The stream has new fields." : "Saved.";
      srLoadAlerts();
      if (srNow.definition.fields.length > fields) document.dispatchEvent(new CustomEvent("graticula-stream-changed"));
    } catch (e) {
      done();
      if (e.status === 409) { srConflict(true); return; }
      if (srRefused(e)) srSay("Not saved. What is wrong is marked in the form.", true);
      else srSay("Not saved.", true, e.message);
    }
  }

  /** Somebody saved in between: the two ways on, in the place of Save, with what each loses. */
  function srConflict(on) {
    for (const id of ["srMine", "srTheirs"]) $(id).hidden = !on;
    for (const id of ["srSave", "srCancel"]) $(id).hidden = on;
    if (!on) return;
    srSay("Not saved. Somebody else saved this stream's processing while you were editing. Save yours and theirs is lost, or load theirs and your changes are lost.", true);
    $("srMine").focus();
  }

  async function srResolve(button) {
    if (srBusy) return;
    const done = srBusyWith(button, button.id === "srMine" ? "Saving…" : "Loading…");
    let theirs;
    try { theirs = await srJson(RULES); } catch (e) { done(); srSay("Not saved.", true, e.message); return; }
    done();
    srConflict(false);
    if (button.id === "srMine") { srNow.version = theirs.version; $("srSave").focus(); await srSave($("srSave")); return; }
    srNow = theirs;
    srDraw();
    srStart = srForm();
    $("srForm").scrollTop = 0;
    $("srHead").focus();
    srSay("This is what they saved.");
  }

  const srForm = () => JSON.stringify([srRead(), srSecrets()]);

  async function srOpen() {
    if (srBusy) return;
    // As it is now: the page may have been open a while.
    try { srNow = await srJson(RULES); } catch (e) { $("srSaid").textContent = e.message; return; }
    srSay("");
    $("srSaid").textContent = "";
    srDraw();
    srConflict(false);
    $("srDialog").showModal();
    $("srForm").scrollTop = 0;
    $("srHead").focus();
    srStart = srForm();
    if (srUnsaved && !srNow.rules.feed) {
      // Filled in after the start was noted, so that closing asks about it.
      const feed = srSection("feed");
      feed.open = true;
      feed.querySelector('[data-f="url"]').value = srUnsaved.url || "";
      feed.querySelector('[data-f="header"]').value = srUnsaved.header || "";
      srAsk();
    }
  }

  const srMayClose = () => !srBusy && (srStart === null || srForm() === srStart || confirm("Close without saving your changes?"));

  // ------------------------------------------------------------------------------------------------------ events

  function srWire() {
    $("srOpen").addEventListener("click", srOpen);
    $("srAlertsMore").addEventListener("click", async () => {
      srAlertsShown = Math.min(500, srAlertsShown + 40);
      await srLoadAlerts();
      if ($("srAlertsMore").hidden) $("srAlertsHead").focus();
    });
    const dialog = $("srDialog");
    dialog.addEventListener("cancel", event => { if (!srMayClose()) event.preventDefault(); });
    dialog.addEventListener("close", () => {
      // The browser gives the focus back without scrolling to it, and on a phone the button is below the map; what is saved may add lines above it.
      if (srMade.length) {
        $("srSaid").textContent = srMade.length === 1 ? `The layer ${srMade[0]} was made and stays in your content.` : `The layers ${srMade.join(", ")} were made and stay in your content.`;
        srMade = [];
      }
      $("srOpen").focus();
      $("srOpen").scrollIntoView({ block: "center" });
    });
    for (const id of ["srX", "srCancel"]) $(id).addEventListener("click", () => { if (srMayClose()) dialog.close(); });
    $("srSave").addEventListener("click", event => srSave(event.currentTarget));
    for (const id of ["srMine", "srTheirs"]) $(id).addEventListener("click", event => srResolve(event.currentTarget));
    $("srForm").addEventListener("submit", event => event.preventDefault());
    $("srForm").addEventListener("click", event => {
      const button = event.target instanceof Element ? event.target.closest("button") : null;
      if (!button) return;
      if (button.id === "srTry") srTry(button);
      else if (button.hasAttribute("data-make")) srMake(button);
      else if (button.hasAttribute("data-forget")) srForget(button);
      else if (button.dataset.add) srAdd(button);
      else if (button.hasAttribute("data-remove")) {
        const row = button.closest("[data-row]"), next = row.nextElementSibling || row.previousElementSibling, section = button.closest(".srSection");
        row.remove();
        // To the next row's own button, or to the one that adds: never to the page.
        (next ? next.querySelector("[data-remove]") : section.querySelector("[data-add]")).focus();
        srAsk();
      }
    });
    $("srForm").addEventListener("input", event => {
      if (event.target.hasAttribute("aria-invalid")) srBadField(event.target, "");
      if ($("srSays").classList.contains("bad")) srSay("");
      srAsk();
    });
    $("srForm").addEventListener("change", async event => {
      const pick = event.target.closest(".srPick");
      if (pick) {
        pick.dataset.from = event.target.dataset.f === "from" ? event.target.value : "";
        if (event.target.dataset.f === "service") await srFillLayers(pick);
        else if (event.target.dataset.f === "layer" && pick.querySelector('[data-f="from"]')) srFillFields(pick, await srLayersOf(srValue(pick, "service")));
      }
      srAsk();
    });
  }

  function srAdd(button) {
    const key = button.dataset.add, rows = button.closest(".srBody").querySelector(`[data-rows="${key}"]`);
    if (rows.children.length >= 20) { srSay("A stream may have at most 20 of each.", true); return; }
    rows.insertAdjacentHTML("beforeend", { tags: srTagRow, calculate: srCalculationRow, alerts: srAlertRow }[key](null));
    const row = rows.lastElementChild;
    for (const pick of row.querySelectorAll(".srPick")) srFillPicker(pick);
    srAsk();
    row.querySelector("input, select").focus();
  }

  document.addEventListener("graticula-stream-ready", async () => {
    srWire();
    await srLoad();
    // Said once: the mark leaves the address, so a reload does not say it of a stream that has been set right since.
    const asked = new URL(location.href);
    if (asked.searchParams.get("feed") === "unsaved") {
      asked.searchParams.delete("feed");
      history.replaceState(history.state, "", asked);
      if (srNow && !srNow.rules.feed) {
        try { srUnsaved = JSON.parse(sessionStorage.getItem("graticula-stream-unsaved")); } catch { /* private mode */ }
        srPut($("srSaid"), "The stream was made, and its address was not saved. Open Processing to save it again.", srUnsaved && srUnsaved.why);
      }
      try { sessionStorage.removeItem("graticula-stream-unsaved"); } catch { /* private mode */ }
    }
    // The panel follows the feed and the alerts while the page is looked at.
    setInterval(() => { if (!document.hidden && srNow && !$("srPart").hidden && !$("srDialog").open) srLoad(); }, 10000);
  });
})();
