/*
  New item › Locator — ADR-326 §5.7. Make a point-address locator from a point layer by saying which of its fields holds
  the house number, the street and the rest, then try it: a search box answers candidates with their scores, as the
  locator's own findAddressCandidates scores them. The organisation's locators are listed first, each with Try.

  Its own file, and every name in it starts with `lc`: Studio's classic scripts share one namespace, and a second
  function of the same name silently replaces the first. Only the parts that change are redrawn — the role table when a
  layer is chosen, the hit list when a search answers — so the control the reader is in keeps its focus, and every
  sentence that arrives later is said in a region with aria-live.
*/
(function (root) {
  "use strict";

  /** The roles a field can have, in the order the form asks for them — ADR-326 §5.1. */
  const lcRoles = [
    { role: "houseNumber", label: "House number", hint: "12, 12/A, 12A" },
    { role: "street", label: "Street", hint: "Lale Sokak, Maple Street" },
    { role: "unit", label: "Unit", hint: "Daire 4, Unit 7" },
    { role: "neighborhood", label: "Neighbourhood", hint: "mahalle" },
    { role: "district", label: "District", hint: "ilçe" },
    { role: "city", label: "City", hint: "il" },
    { role: "postal", label: "Postal code", hint: "" },
    { role: "fullAddress", label: "Full address", hint: "only for points with no street" },
  ];

  /** Field names that usually mean a role, Turkish and English, matched after folding. */
  const lcGuesses = {
    houseNumber: /^(kapi(_?no)?|kapino|bina_?no|no|nr|num(ber)?|house_?(no|num(ber)?)?|addnum|add_?number|hno|street_?number|st_?num)$/,
    street: /^(sokak|cadde|yol|street|st_?name|street_?name|road|stname|sokak_?adi|cadde_?sokak|address_?street)$/,
    unit: /^(bagimsiz(_?bolum)?|daire|unit|unit_?name|apt|apartment|subaddr|suite)$/,
    neighborhood: /^(mahalle|mah|neighbou?rhood|nbrhd|quarter)$/,
    district: /^(ilce|district|borough|county|town)$/,
    city: /^(il|sehir|city|locality|province)$/,
    postal: /^(posta(_?kodu)?|postal(_?code)?|post_?code|zip(_?code)?|postcode)$/,
    fullAddress: /^(adres|address|full_?address|tam_?adres|single_?line)$/,
  };

  function lcFold(text) {
    return String(text || "").toLocaleLowerCase("tr").normalize("NFD").replace(/[̀-ͯ]/g, "")
      .replace(/ı/g, "i").replace(/[^a-z0-9_]/g, "_");
  }

  /** The field each role most likely is, from the field names alone; a field is given to one role at most. */
  function lcGuessRoles(fields) {
    const taken = new Set();
    const chosen = {};
    for (const { role } of lcRoles) {
      const field = (fields || []).find(f => !taken.has(f.name) && lcGuesses[role].test(lcFold(f.name)));
      if (field) { chosen[role] = field.name; taken.add(field.name); }
    }
    return chosen;
  }

  /** The fields a role can be read from: text and whole numbers. */
  function lcUsableFields(fields) {
    const usable = new Set(["esriFieldTypeString", "esriFieldTypeInteger", "esriFieldTypeSmallInteger", "esriFieldTypeBigInteger"]);
    return (fields || []).filter(f => usable.has(f.type));
  }

  /** Why a mapping cannot be sent, or null when it can — the same rule the server applies (ADR-326 §5.1). */
  function lcMappingProblem(chosen) {
    if (!chosen.street && !chosen.fullAddress) return "Choose the field that holds the street, or one that holds the full address.";
    if (!chosen.houseNumber && !chosen.fullAddress) return "Choose the field that holds the house number, or one that holds the full address.";
    const used = Object.values(chosen);
    const twice = used.find((v, i) => used.indexOf(v) !== i);
    return twice ? `'${twice}' is chosen for two roles; a field fills one.` : null;
  }

  /** The rows the hit list draws, from a findAddressCandidates answer. */
  function lcHitRows(answer) {
    return ((answer && answer.candidates) || []).map(c => ({
      address: c.address,
      score: Math.round(Number(c.score) * 100) / 100,
      type: (c.attributes && c.attributes.Addr_type) || "",
      status: (c.attributes && c.attributes.Status) || "",
    }));
  }

  /** What the try box says once a search has answered. */
  function lcHitSentence(rows, text) {
    if (!rows.length) return `Nothing was found for “${text}”.`;
    const best = rows[0];
    return `${rows.length} ${rows.length === 1 ? "candidate" : "candidates"} for “${text}”; the best scores ${best.score}${best.status === "T" ? ", tied with another" : ""}.`;
  }

  /** Who a locator is shared with, in the words Content uses. */
  function lcSharingLabel(sharing) {
    return { public: "Everyone (public)", org: "Organization", shared: "Groups", private: "Owner only" }[sharing] || "Owner only";
  }

  const api = { lcSharingLabel, lcRoles, lcGuessRoles, lcUsableFields, lcMappingProblem, lcHitRows, lcHitSentence, lcFold };
  if (typeof module === "object" && module.exports) { module.exports = api; return; }
  root.GraticulaLocatorStudio = api;

  // ---------- the dialog ----------

  const $ = id => document.getElementById(id);
  const lcEscape = value => String(value ?? "").replace(/[&<>"']/g,
    c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

  let lcLayers = [];
  let lcLayerFields = [];
  let lcTrying = null;

  function lcHeaders(json) {
    const headers = { Accept: "application/json" };
    try { const t = sessionStorage.getItem("gis-token"); if (t) headers.Authorization = "Bearer " + t; } catch { /* no storage */ }
    if (json) headers["Content-Type"] = "application/json";
    return headers;
  }

  async function lcJson(url, init) {
    const response = await fetch(url, init || { headers: lcHeaders() });
    const answer = await response.json().catch(() => null);
    if (!response.ok || !answer || answer.error) {
      const said = (answer && ((answer.error && answer.error.message) || answer.message || answer.title)) || `${response.status}`;
      throw new Error(String(said).replace(/\.+$/, ""));
    }
    return answer;
  }

  function lcStyle() {
    if ($("lcStyle")) return;
    const style = document.createElement("style");
    style.id = "lcStyle";
    style.textContent = `
      .lc-roles { display: grid; grid-template-columns: minmax(9rem, max-content) minmax(0, 1fr); gap: 6px 12px; align-items: center; margin: 8px 0; }
      .lc-roles label { font-weight: 600; }
      .lc-roles label span { display: block; font-weight: 400; color: var(--muted); font-size: var(--t-small); }
      .lc-roles select, #lcLayer, #lcTitle, #lcQuery { width: 100%; min-width: 0; min-height: 36px; }
      .lc-list { list-style: none; margin: 0 0 12px; padding: 0; }
      .lc-list li { display: flex; gap: 8px; align-items: center; justify-content: space-between; padding: 6px 0; border-bottom: 1px solid var(--rule); }
      .lc-list li > span { min-width: 0; overflow-wrap: anywhere; }
      .lc-search { display: flex; gap: 8px; }
      .lc-search input { flex: 1 1 auto; }
      .lc-hits { margin: 8px 0 0; padding-left: 1.5em; }
      .lc-hits li { padding: 6px 0; border-bottom: 1px solid var(--rule); overflow-wrap: anywhere; }
      .lc-hits .lc-score { font-variant-numeric: tabular-nums; font-weight: 600; margin-right: 6px; }
      .lc-hits .lc-type, .lc-list .lc-type { color: var(--muted); font-size: var(--t-small); }
      .lc-address code { overflow-wrap: anywhere; word-break: break-all; }
      @media (max-width: 480px) {
        .lc-roles { grid-template-columns: minmax(0, 1fr); gap: 2px; }
        .lc-roles select { margin-bottom: 8px; }
        .lc-search { flex-direction: column; }
      }`;
    document.head.appendChild(style);
  }

  function lcDraw() {
    lcStyle();
    lcTrying = null;
    $("addItemTitle").textContent = "New locator";
    $("addItemBody").innerHTML = `
      <p class="hint">A locator finds addresses in a point layer of your own: each point is one address, matched in
        Turkish or English, misspelt or abbreviated, and scored out of 100. Maps, the Search widget and ArcGIS clients
        find it through this organisation's portal.</p>
      <h3 class="lc-head">Your locators</h3>
      <ul class="lc-list" id="lcList"><li><span>Reading…</span></li></ul>
      <h3 class="lc-head">Make one from a layer</h3>
      <div class="stacked"><label for="lcLayer">Point layer</label>
        <select id="lcLayer" aria-describedby="lcSays"><option value="">Reading layers…</option></select></div>
      <div id="lcRoles"></div>
      <div class="stacked"><label for="lcTitle">Title</label>
        <input type="text" id="lcTitle" maxlength="250" autocomplete="off"></div>
      <p class="hint" id="lcSays" role="status" aria-live="polite"></p>`;
    $("addItemFoot").innerHTML = `
      <button type="button" class="ghost" id="lcBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="lcCancel">Cancel</button>
      <button type="button" class="primary" id="lcCreate">Create locator</button>`;
    $("lcLayer").focus();
    lcReadList();
    lcReadLayers();
  }

  async function lcReadList() {
    const list = $("lcList");
    try {
      const answer = await lcJson("/content/locators");
      if (!$("lcList")) return;
      list.innerHTML = answer.locators.length
        ? answer.locators.map(l => `<li><span>${lcEscape(l.title)} <span class="lc-type">· ${lcEscape(lcSharingLabel(l.sharing))}</span></span>
            <button type="button" class="ghost lc-try" data-lc="${lcEscape(l.id)}">Try</button></li>`).join("")
        : "<li><span>None yet.</span></li>";
      list.lcLocators = answer.locators;
    } catch (e) {
      list.innerHTML = `<li><span class="bad-inline">The locators could not be read: ${lcEscape(e.message)}.</span></li>`;
    }
  }

  async function lcReadLayers() {
    const select = $("lcLayer");
    try {
      const answer = await lcJson("/admin/layers");
      lcLayers = (answer.layers || answer || []).filter(l => l.arcGisServable && l.url && l.service);
      if (!$("lcLayer")) return;
      select.innerHTML = `<option value="">Choose a layer</option>` + lcLayers.map((l, i) =>
        `<option value="${i}">${lcEscape(l.title || l.name)} (${lcEscape(l.folder ? l.folder + "/" : "")}${lcEscape(l.service)})</option>`).join("");
    } catch (e) {
      select.innerHTML = `<option value="">No layers</option>`;
      $("lcSays").textContent = `The layers could not be read: ${e.message}.`;
    }
  }

  async function lcChooseLayer() {
    const says = $("lcSays");
    const roles = $("lcRoles");
    roles.innerHTML = "";
    lcLayerFields = [];
    const layer = lcLayers[Number($("lcLayer").value)];
    if (!layer || $("lcLayer").value === "") { says.textContent = ""; return; }
    says.textContent = "Reading the layer's fields…";
    try {
      const doc = await lcJson(`${layer.url}?f=json`);
      if (doc.geometryType !== "esriGeometryPoint" && doc.geometryType !== "esriGeometryMultipoint") {
        says.textContent = `${layer.title || layer.name} is not a point layer, and a locator finds addresses in points. Choose another.`;
        return;
      }
      lcLayerFields = lcUsableFields(doc.fields);
      const chosen = lcGuessRoles(lcLayerFields);
      const options = selected => `<option value="">Not in this layer</option>` + lcLayerFields.map(f =>
        `<option value="${lcEscape(f.name)}"${f.name === selected ? " selected" : ""}>${lcEscape(f.alias && f.alias !== f.name ? `${f.alias} (${f.name})` : f.name)}</option>`).join("");
      roles.innerHTML = `<fieldset class="lc-fieldset"><legend>Which field holds each part of the address</legend><div class="lc-roles">${
        lcRoles.map(r => `<label for="lcRole-${r.role}">${r.label}${r.hint ? `<span>${lcEscape(r.hint)}</span>` : ""}</label>
          <select id="lcRole-${r.role}" data-role="${r.role}">${options(chosen[r.role])}</select>`).join("")}</div></fieldset>`;
      if (!$("lcTitle").value.trim()) $("lcTitle").value = `${layer.title || layer.name} addresses`;
      const guessed = Object.keys(chosen).length;
      says.textContent = `${lcLayerFields.length} fields can be used; ${guessed} ${guessed === 1 ? "was" : "were"} matched to a role by name. Check them.`;
    } catch (e) {
      says.textContent = `The layer could not be read: ${e.message}.`;
    }
  }

  function lcChosen() {
    const chosen = {};
    for (const select of document.querySelectorAll("#lcRoles select[data-role]")) {
      if (select.value) chosen[select.dataset.role] = select.value;
    }
    return chosen;
  }

  async function lcCreate(button) {
    const says = $("lcSays");
    says.classList.remove("bad-inline");
    const layer = lcLayers[Number($("lcLayer").value)];
    if (!layer || $("lcLayer").value === "") { says.textContent = "Choose a point layer."; says.classList.add("bad-inline"); $("lcLayer").focus(); return; }
    if (!lcLayerFields.length) { says.textContent = "Choose a point layer whose fields can be read."; says.classList.add("bad-inline"); $("lcLayer").focus(); return; }
    const chosen = lcChosen();
    const problem = lcMappingProblem(chosen);
    if (problem) { says.textContent = problem; says.classList.add("bad-inline"); ($("lcRole-street") || $("lcLayer")).focus(); return; }
    const title = $("lcTitle").value.trim();
    if (!title) { says.textContent = "Give the locator a title."; says.classList.add("bad-inline"); $("lcTitle").focus(); return; }
    button.disabled = true;
    says.textContent = "Building the locator's index…";
    try {
      const answer = await lcJson("/content/locators", {
        method: "POST", headers: lcHeaders(true),
        body: JSON.stringify({ title, folder: layer.folder || null, service: layer.service, layer: layer.layerIndex, fields: chosen }),
      });
      lcTry(answer.locator, answer.warning);
    } catch (e) {
      says.textContent = `The locator was not made: ${e.message}.`;
      says.classList.add("bad-inline");
      button.disabled = false;
    }
  }

  function lcTry(locator, warning) {
    lcStyle();
    lcTrying = locator;
    $("addItemTitle").textContent = `Try ${locator.title}`;
    const points = locator.index && locator.index.points != null ? `${Number(locator.index.points).toLocaleString("en-US")} address points. ` : "";
    $("addItemBody").innerHTML = `
      <p class="hint">${lcEscape(points)}Type an address the way people write it — misspelt, abbreviated, Turkish or
        English. Each candidate shows the score out of 100 the locator gives it. ${warning ? lcEscape(warning) : ""}</p>
      <p class="hint lc-address">Its address: <code>${lcEscape(locator.url)}</code>. Shared with:
        ${lcEscape(lcSharingLabel(locator.sharing))} — share it as any item to let others use it.</p>
      <form class="lc-search" id="lcSearch" role="search">
        <label for="lcQuery" class="sr-only">Address</label>
        <input type="search" id="lcQuery" autocomplete="off" placeholder="Lale Sk. No:12 Çankaya" aria-describedby="lcTrySays">
        <button type="submit" class="primary" id="lcFind">Find</button>
      </form>
      <p class="hint" id="lcTrySays" role="status" aria-live="polite"></p>
      <ol class="lc-hits" id="lcHits"></ol>`;
    $("addItemFoot").innerHTML = `
      <button type="button" class="ghost" id="lcToList">All locators</button>
      <span class="fill"></span>
      <button type="button" class="primary" id="lcDone">Done</button>`;
    $("lcQuery").focus();
  }

  async function lcFind() {
    const text = $("lcQuery").value.trim();
    const says = $("lcTrySays");
    if (!text) { says.textContent = "Type an address to find."; return; }
    says.textContent = "Finding…";
    try {
      const answer = await lcJson(`${lcTrying.url}/findAddressCandidates?f=json&outFields=Addr_type,Status&maxLocations=10&SingleLine=${encodeURIComponent(text)}`);
      const rows = lcHitRows(answer);
      $("lcHits").innerHTML = rows.map(r => `<li><span class="lc-score"><span class="sr-only">Score </span>${r.score}</span>${lcEscape(r.address)}
        <span class="lc-type">${lcEscape(r.type)}</span></li>`).join("");
      says.textContent = lcHitSentence(rows, text);
    } catch (e) {
      $("lcHits").innerHTML = "";
      says.textContent = `The locator did not answer: ${e.message}.`;
    }
  }

  document.addEventListener("change", event => {
    if (event.target instanceof Element && event.target.id === "lcLayer") lcChooseLayer();
  });

  document.addEventListener("submit", event => {
    if (event.target instanceof Element && event.target.id === "lcSearch") { event.preventDefault(); lcFind(); }
  });

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindLocator, #lcBack, #lcCancel, #lcCreate, #lcToList, #lcDone, .lc-try") : null;
    if (!t) return;
    if (t.id === "kindLocator" || t.id === "lcToList") lcDraw();
    else if (t.id === "lcBack") {
      // The New item dialog's first screen, which console.js draws.
      if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } // eslint-disable-line no-undef
    } else if (t.id === "lcCancel" || t.id === "lcDone") $("addItem").close();
    else if (t.id === "lcCreate") lcCreate(t);
    else if (t.classList.contains("lc-try")) {
      const found = ($("lcList").lcLocators || []).find(l => l.id === t.dataset.lc);
      if (found) lcTry(found);
    }
  });
})(typeof globalThis !== "undefined" ? globalThis : this);
