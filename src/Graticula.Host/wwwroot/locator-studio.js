/*
  New item › Locator — ADR-326 §5.7. Make a point-address locator from a point layer by saying which of its fields holds
  the house number, the street and the rest, then try it: a search box answers candidates with their scores, as the
  locator's own findAddressCandidates scores them. A locator's item page (console.js `showDocumentItem`) calls `lcItem`
  for its source, its fields, its index, Rebuild and the same try box.

  Its own file, and every name in it starts with `lc`: Studio's classic scripts share one namespace, and a second
  function of the same name silently replaces the first. Only the parts that change are redrawn — the role table when a
  layer is chosen, the hit list when a search answers — so the control the reader is in keeps its focus, and every
  sentence that arrives later is said in a region with aria-live that was on the page before it.
*/
(function (root) {
  "use strict";

  /** The roles a field can have, in the order the form asks for them — ADR-326 §5.1. */
  const lcRoles = [
    { role: "houseNumber", label: "House number", hint: "12, 12/A, 12A" },
    { role: "street", label: "Street", hint: "Lale Sokak, Maple Street" },
    { role: "unit", label: "Unit", hint: "Daire 4, Unit 7" },
    { role: "neighborhood", label: "Neighborhood", hint: "mahalle" },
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

  /** What each kind of candidate is called on screen, for the codes the service answers in Addr_type. */
  const lcTypeWords = {
    PointAddress: "Address point", Subaddress: "Unit", StreetName: "Street", Locality: "Place", Postal: "Postal code",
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

  /** Whether a layer document is one a locator can be built from. */
  const lcIsPointLayer = doc => !!doc && (doc.geometryType === "esriGeometryPoint" || doc.geometryType === "esriGeometryMultipoint");

  /**
   * Why a mapping cannot be sent, and the role whose control the reader is sent to, or null when it can — the same rule
   * the server applies (ADR-326 §5.1).
   */
  function lcMappingProblem(chosen) {
    if (!chosen.street && !chosen.fullAddress) return { role: "street", text: "Choose the field that holds the street, or one that holds the full address." };
    if (!chosen.houseNumber && !chosen.fullAddress) return { role: "houseNumber", text: "Choose the field that holds the house number, or one that holds the full address." };
    const roles = Object.keys(chosen);
    for (let i = 0; i < roles.length; i++) {
      const earlier = roles.slice(0, i).find(r => chosen[r] === chosen[roles[i]]);
      if (earlier) return { role: roles[i], text: `'${chosen[roles[i]]}' is chosen for two roles; a field fills one.` };
    }
    return null;
  }

  /** A score as the try box shows it: one decimal, out of 100. */
  const lcScore = value => (Math.round(Number(value) * 10) / 10).toFixed(1);

  /** The rows the hit list draws, from a findAddressCandidates answer. */
  function lcHitRows(answer) {
    return ((answer && answer.candidates) || []).map(c => {
      const code = (c.attributes && c.attributes.Addr_type) || "";
      return {
        address: c.address,
        score: lcScore(c.score),
        type: lcTypeWords[code] || code,
        status: (c.attributes && c.attributes.Status) || "",
      };
    });
  }

  /** What the try box says once a search has answered. */
  function lcHitSentence(rows, text) {
    if (!rows.length) return `Nothing was found for “${text}”.`;
    const best = rows[0];
    return `${rows.length} ${rows.length === 1 ? "candidate" : "candidates"} for “${text}”; the best scores ${best.score} of 100${best.status === "T" ? ", tied with another" : ""}.`;
  }

  /** Who a locator is shared with, in the words Content uses. */
  function lcSharingLabel(sharing) {
    return { public: "Everyone (public)", org: "Organization", shared: "Groups", private: "Owner only" }[sharing] || "Owner only";
  }

  /** The sentence for a layer read that has not come to a choice, or null when it has. */
  function lcLayerSentence(state, failure) {
    if (state === "reading") return "Still reading your layers…";
    if (state === "failed") return `Your layers could not be read: ${failure}. Close this and try again.`;
    if (state === "none") return "None of your layers holds points. Publish a point layer of addresses first.";
    return null;
  }

  /** How widely a scope reaches, for comparing a locator's with its layer's; a group scope adds only its groups. */
  const lcRank = scope => ({ public: 3, allorganizations: 2, organization: 1, org: 1 }[scope] || 0);

  /**
   * Who may use the locator and may not open its source layer — D-529. `locator` and `layer` are `{ sharing, groups }`,
   * sharing in the words of Studio's MAP_SCOPES and groups by name; `layer.groupsUnnamed` counts groups the reader is not
   * told the names of. Answers the reader classes in order, widest first: `anonymous`, `otherorgs`, `org`, and
   * `{ group, sure }` for a locator group the layer is not shared with (`sure` false when the layer has unnamed groups).
   */
  function lcBeyond(locator, layer, multiTenant = true) {
    const mine = lcRank(locator.sharing);
    const theirs = lcRank(layer.sharing);
    const beyond = [];
    if (mine >= 3 && theirs < 3) beyond.push("anonymous");
    // Only where there are other organizations to reach (console.js `isMultiTenant`).
    if (mine >= 2 && theirs < 2 && multiTenant) beyond.push("otherorgs");
    if (mine >= 1 && theirs < 1) beyond.push("org");
    // A group adds readers only where the scope does not already reach them: the organization's members read anything
    // shared with the organization, whichever groups they are in.
    if (mine < 1 && theirs < 1) {
      const held = new Set(layer.groups || []);
      const unnamed = Number(layer.groupsUnnamed || 0) > 0;
      for (const group of locator.groups || []) {
        if (!held.has(group)) beyond.push({ group, sure: !unnamed });
      }
    }
    return beyond;
  }

  /** The warning for those readers, or "" when there are none. */
  function lcBeyondSentence(beyond, layerName) {
    if (!beyond.length) return "";
    const words = { anonymous: "anybody who is not signed in", otherorgs: "members of the other organizations on this server",
      org: "members of this organization" };
    const groups = beyond.filter(b => typeof b === "object");
    const named = beyond.filter(b => typeof b === "string").map(b => words[b]);
    if (groups.length) named.push(`members of ${groups.length === 1 ? "the group" : "the groups"} ${groups.map(g => `“${g.group}”`).join(", ")}`);
    const who = named.length > 1 ? `${named.slice(0, -1).join(", ")} and ${named[named.length - 1]}` : named[0];
    const can = groups.length && groups.every(g => !g.sure) && named.length === 1 ? "may be able to" : "can";
    return `Shared more widely than its layer: ${who} ${can} use this locator but cannot open ${layerName}. `
      + "The locator answers them from its own index, so they can find that layer's addresses one search at a time. "
      + "Share the layer as widely, or share the locator less widely, if they should not.";
  }

  /** The layer list's index of the layer a locator is built from, or -1 (D-528). */
  function lcLayerIndexOf(layers, source) {
    if (!source) return -1;
    return (layers || []).findIndex(l => l.service === source.service && (l.folder || null) === (source.folder || null)
      && Number(l.layerIndex) === Number(source.layer));
  }

  const api = {
    lcBeyond, lcBeyondSentence, lcRank, lcLayerIndexOf,
    lcLayerSentence, lcSharingLabel, lcRoles, lcGuessRoles, lcUsableFields, lcIsPointLayer, lcMappingProblem, lcHitRows, lcHitSentence, lcFold, lcScore,
  };
  if (typeof module === "object" && module.exports) { module.exports = api; return; }
  root.GraticulaLocatorStudio = api;

  // ---------- shared by the dialog and the item page ----------

  const $ = id => document.getElementById(id);
  const lcEscape = value => String(value ?? "").replace(/[&<>"']/g,
    c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

  let lcLayers = [];
  let lcLayerFields = [];
  let lcTrying = null;
  let lcBusy = false;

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
      const said = (answer && ((answer.error && (answer.error.message || answer.error)) || answer.message || answer.title)) || `${response.status}`;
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
      .lc-roles select, #lcLayer, #lcTitle, .lc-search input { width: 100%; min-width: 0; min-height: 36px; }
      .lc-list { list-style: none; margin: 0 0 12px; padding: 0; }
      .lc-list li { display: flex; gap: 8px; align-items: center; justify-content: space-between; padding: 6px 0; border-bottom: 1px solid var(--rule); }
      .lc-list li > span { min-width: 0; overflow-wrap: anywhere; }
      .lc-search { display: flex; gap: 8px; }
      .lc-search input { flex: 1 1 auto; }
      .lc-hits { margin: 8px 0 0; padding-left: 1.5em; }
      .lc-hits li { padding: 6px 0; border-bottom: 1px solid var(--rule); overflow-wrap: anywhere; }
      .lc-hits .lc-score { font-variant-numeric: tabular-nums; font-weight: 600; margin-right: 6px; }
      .lc-hits .lc-type, .lc-list .lc-type { color: var(--muted); font-size: var(--t-small); }
      .lc-address code, .lc-facts code { overflow-wrap: anywhere; }
      .lc-facts code.lc-url { display: block; margin-bottom: 4px; overflow-wrap: anywhere; word-break: normal; }
      .lc-address code { word-break: break-all; }
      .lc-facts { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: 4px 12px; margin: 8px 0 12px; }
      .lc-facts dt { font-weight: 600; }
      .lc-facts dd { margin: 0; min-width: 0; }
      .lc-wider { display: block; margin: 4px 0 12px; overflow-wrap: anywhere; }
      .lc-wider:empty { display: none; }
      button[aria-disabled="true"] { opacity: .6; cursor: progress; }
      @media (max-width: 480px) {
        .lc-roles { grid-template-columns: minmax(0, 1fr); gap: 2px; }
        .lc-roles select { margin-bottom: 8px; }
        .lc-search { flex-direction: column; }
        .lc-facts { grid-template-columns: minmax(0, 1fr); }
        .lc-facts dd { margin-bottom: 6px; }
      }`;
    document.head.appendChild(style);
  }

  /** The try box's markup; `p` prefixes its ids, so the dialog's and the item page's never share one. */
  function lcTryMarkup(p) {
    return `
      <form class="lc-search" id="${p}Search" role="search" data-lc-try="${p}">
        <label for="${p}Query" class="sr-only">Address</label>
        <input type="search" id="${p}Query" autocomplete="off" placeholder="Lale Sk. No:12 Çankaya" aria-describedby="${p}TrySays">
        <button type="submit" class="primary" id="${p}Find">Find</button>
      </form>
      <p class="hint" id="${p}TrySays" role="status" aria-live="polite"></p>
      <ol class="lc-hits" id="${p}Hits"></ol>`;
  }

  async function lcFind(p, url) {
    const text = $(`${p}Query`).value.trim();
    const says = $(`${p}TrySays`);
    if (!text) { says.textContent = "Type an address to find."; return; }
    says.textContent = "Finding…";
    try {
      const answer = await lcJson(`${url}/findAddressCandidates?f=json&outFields=Addr_type,Status&maxLocations=10&SingleLine=${encodeURIComponent(text)}`);
      const rows = lcHitRows(answer);
      $(`${p}Hits`).innerHTML = rows.map(r => `<li><span class="lc-score"><span class="sr-only">Score </span>${r.score}<span class="sr-only"> of 100</span></span>${lcEscape(r.address)}
        <span class="lc-type">${lcEscape(r.type)}</span></li>`).join("");
      says.textContent = lcHitSentence(rows, text);
    } catch (e) {
      $(`${p}Hits`).innerHTML = "";
      says.textContent = `The locator did not answer: ${e.message}.`;
    }
  }

  // ---------- the New item dialog ----------

  /**
   * The locator being changed (D-528): `{ id, title, source, fields }` while the form edits one, null while it makes one.
   * The same form for both, so a field is chosen the same way whichever it is.
   */
  let lcEditing = null;

  /** What the item page says once it is drawn again after an edit, or null. */
  let lcAfterEdit = null;

  function lcDraw(editing) {
    lcStyle();
    lcTrying = null;
    lcBusy = false;
    lcEditing = editing || null;
    $("addItemTitle").textContent = lcEditing ? `Edit ${lcEditing.title}` : "New locator";
    // The form first and the list of locators after it: the list arrives later, and above the form it pushed the focused
    // select under the dialog's footer on a phone (design review 2026-12-08, WCAG 2.4.11).
    $("addItemBody").innerHTML = `
      <p class="hint">A locator finds addresses in a point layer of your own: each point is one address, matched in
        Turkish or English, misspelled or abbreviated, and scored out of 100. Maps, the Search widget and ArcGIS clients
        find it through this organization's portal.</p>
      <div class="stacked"><label for="lcLayer">Point layer</label>
        <select id="lcLayer" aria-describedby="lcSays"><option value="">Reading your layers…</option></select></div>
      <div id="lcRoles"></div>
      <div class="stacked"><label for="lcTitle">Title</label>
        <input type="text" id="lcTitle" maxlength="250" autocomplete="off"></div>
      <p class="hint" id="lcSays" role="status" aria-live="polite">Reading your layers…</p>
      ${lcEditing ? `<p class="hint">Saving keeps the locator's address, its sharing and its place in the portal's order, and
        builds its index again from the layer and fields chosen here.</p>` : `<h3 class="lc-head">Your locators</h3>
      <ul class="lc-list" id="lcList"><li><span>Reading…</span></li></ul>`}`;
    $("addItemFoot").innerHTML = lcEditing ? `
      <span class="fill"></span>
      <button type="button" class="ghost" id="lcCancel">Cancel</button>
      <button type="button" class="primary" id="lcSaveEdit" aria-describedby="lcSays">Save changes</button>` : `
      <button type="button" class="ghost" id="lcBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="lcCancel">Cancel</button>
      <button type="button" class="primary" id="lcCreate" aria-describedby="lcSays">Create locator</button>`;
    if (lcEditing) $("lcTitle").value = lcEditing.title || "";
    $("lcLayer").focus();
    if (!lcEditing) lcReadList();
    lcReadLayers();
  }


  async function lcReadList() {
    const list = $("lcList");
    try {
      const answer = await lcJson("/content/locators");
      if (!$("lcList")) return;
      list.innerHTML = answer.locators.length
        ? answer.locators.map(l => `<li><span><a href="#/item/${encodeURIComponent(l.id)}" class="lc-open">${lcEscape(l.title)}</a>
            <span class="lc-type">· ${lcEscape(lcSharingLabel(l.sharing))}</span></span>
            <button type="button" class="ghost lc-try" data-lc="${lcEscape(l.id)}">Try<span class="sr-only"> ${lcEscape(l.title)}</span></button></li>`).join("")
        : "<li><span>None yet.</span></li>";
      list.lcLocators = answer.locators;
    } catch (e) {
      list.innerHTML = `<li><span class="bad-inline">The locators could not be read: ${lcEscape(e.message)}.</span></li>`;
    }
  }

  /** Says a sentence in the form's status line; only a refusal is red, and a neutral sentence takes the red off. */
  function lcSay(text, bad) {
    const says = $("lcSays");
    if (!says) return;
    says.textContent = text;
    says.classList.toggle("bad-inline", !!bad);
  }

  /** What the layer read has come to: `reading`, `failed`, `none` or `ready` (design review 2026-12-08). */
  let lcLayerState = "reading";
  let lcLayerFailure = "";

  /** Each layer's fields, read once when it is chosen. */
  const lcFieldsRead = new Map();

  async function lcReadLayers() {
    const select = $("lcLayer");
    lcLayerState = "reading";
    lcLayerFailure = "";
    lcSay("Reading your layers…");
    try {
      // One read: the listing names each layer's geometry type, so no layer's own document is fetched to choose (ADR-326).
      const answer = await lcJson("/admin/layers");
      lcLayers = (answer.layers || answer || []).filter(l => l.arcGisServable && l.url && l.service && lcIsPointLayer(l));
      if (!$("lcLayer")) return;
      if (!lcLayers.length) {
        lcLayerState = "none";
        select.innerHTML = `<option value="">No point layers</option>`;
        $("lcCreate")?.setAttribute("aria-disabled", "true");
        lcSay(lcLayerSentence("none"));
        return;
      }
      select.innerHTML = `<option value="">Choose a point layer</option>` + lcLayers.map((l, i) =>
        `<option value="${i}">${lcEscape(l.title || l.name)} (${lcEscape(l.folder ? l.folder + "/" : "")}${lcEscape(l.service)})</option>`).join("");
      lcLayerState = "ready";
      lcSay(`${lcLayers.length} point ${lcLayers.length === 1 ? "layer" : "layers"} to choose from.`);
      // Editing: the layer it is built from, chosen, and its fields as they are mapped now (D-528).
      const at = lcEditing ? lcLayerIndexOf(lcLayers, lcEditing.source) : -1;
      if (at >= 0) { select.value = String(at); await lcChooseLayer(lcEditing.fields); }
      else if (lcEditing) lcSay("The layer this locator is built from is not among your point layers. Choose one.");
    } catch (e) {
      lcLayerState = "failed";
      lcLayerFailure = e.message;
      if (!$("lcLayer")) return;
      select.innerHTML = `<option value="">No layers</option>`;
      lcSay(lcLayerSentence("failed", e.message), true);
    }
  }

  async function lcChooseLayer(preset) {
    const roles = $("lcRoles");
    roles.innerHTML = "";
    lcLayerFields = [];
    const layer = lcLayers[Number($("lcLayer").value)];
    if (!layer || $("lcLayer").value === "") { lcSay(""); return; }
    let fields = lcFieldsRead.get(layer.url);
    if (!fields) lcSay("Reading the layer's fields…");
    try {
      if (!fields) {
        fields = (await lcJson(`${layer.url}?f=json`)).fields || [];
        lcFieldsRead.set(layer.url, fields);
      }
      if (lcLayers[Number($("lcLayer").value)] !== layer) return;
      lcLayerFields = lcUsableFields(fields);
      // The mapping the locator has, when the layer it is built from is the one chosen; a guess from the names otherwise.
      const chosen = preset && typeof preset === "object" && !(preset instanceof Event) ? { ...preset } : lcGuessRoles(lcLayerFields);
      const options = selected => `<option value="">Not in this layer</option>` + lcLayerFields.map(f =>
        `<option value="${lcEscape(f.name)}"${f.name === selected ? " selected" : ""}>${lcEscape(f.alias && f.alias !== f.name ? `${f.alias} (${f.name})` : f.name)}</option>`).join("");
      roles.innerHTML = `<fieldset class="lc-fieldset"><legend>Which field holds each part of the address</legend><div class="lc-roles">${
        lcRoles.map(r => `<label for="lcRole-${r.role}">${r.label}${r.hint ? `<span>${lcEscape(r.hint)}</span>` : ""}</label>
          <select id="lcRole-${r.role}" data-role="${r.role}">${options(chosen[r.role])}</select>`).join("")}</div></fieldset>`;
      if (!$("lcTitle").value.trim()) $("lcTitle").value = `${layer.title || layer.name} addresses`;
      const guessed = Object.keys(chosen).length;
      lcSay(preset && typeof preset === "object" && !(preset instanceof Event)
        ? `${lcLayerFields.length} fields can be used; ${guessed} ${guessed === 1 ? "role is" : "roles are"} mapped as the locator has them now.`
        : `${lcLayerFields.length} fields can be used; ${guessed} ${guessed === 1 ? "was" : "were"} matched to a role by name. Check them.`);
    } catch (e) {
      lcSay(`The layer could not be read: ${e.message}.`, true);
    }
  }

  function lcChosen() {
    const chosen = {};
    for (const select of document.querySelectorAll("#lcRoles select[data-role]")) {
      if (select.value) chosen[select.dataset.role] = select.value;
    }
    return chosen;
  }

  /** A refusal said beside the form's last line, and the reader sent to the control it is about. */
  function lcRefuse(text, control) {
    lcSay(text, true);
    if (control) control.focus();
    $("lcSays").scrollIntoView({ block: "nearest" });
  }

  async function lcCreate(button) {
    // Busy is aria-disabled, not disabled: a disabled button drops the focus to the page (design review 2026-12-08).
    if (lcBusy) return;
    // The layer read says where it is: still reading, failed with its cause, or found no point layer.
    const waiting = lcLayerSentence(lcLayerState, lcLayerFailure);
    if (waiting) {
      if (lcLayerState === "reading") lcSay(waiting); else lcRefuse(waiting);
      return;
    }
    const layer = lcLayers[Number($("lcLayer").value)];
    if (!layer || $("lcLayer").value === "") { lcRefuse("Choose a point layer.", $("lcLayer")); return; }
    if (!lcLayerFields.length) { lcRefuse("Choose a point layer whose fields can be read.", $("lcLayer")); return; }
    const chosen = lcChosen();
    const problem = lcMappingProblem(chosen);
    if (problem) { lcRefuse(problem.text, $(`lcRole-${problem.role}`) || $("lcLayer")); return; }
    const title = $("lcTitle").value.trim();
    if (!title) { lcRefuse("Give the locator a title.", $("lcTitle")); return; }
    lcBusy = true;
    button.setAttribute("aria-disabled", "true");
    lcSay("Building the locator's index…");
    try {
      const answer = await lcJson("/content/locators", {
        method: "POST", headers: lcHeaders(true),
        body: JSON.stringify({ title, folder: layer.folder || null, service: layer.service, layer: layer.layerIndex, fields: chosen }),
      });
      lcBusy = false;
      lcTry(answer.locator, answer.warning, "Created. Try an address.");
    } catch (e) {
      lcBusy = false;
      button.removeAttribute("aria-disabled");
      lcRefuse(`The locator was not made: ${e.message}.`, button);
    }
  }

  /** Sends the changed definition (D-528), then shows the item page again with what the rebuild found. */
  async function lcSaveEdit(button) {
    if (lcBusy || !lcEditing) return;
    const waiting = lcLayerSentence(lcLayerState, lcLayerFailure);
    if (waiting) {
      if (lcLayerState === "reading") lcSay(waiting); else lcRefuse(waiting);
      return;
    }
    const layer = lcLayers[Number($("lcLayer").value)];
    if (!layer || $("lcLayer").value === "") { lcRefuse("Choose a point layer.", $("lcLayer")); return; }
    if (!lcLayerFields.length) { lcRefuse("Choose a point layer whose fields can be read.", $("lcLayer")); return; }
    const chosen = lcChosen();
    const problem = lcMappingProblem(chosen);
    if (problem) { lcRefuse(problem.text, $(`lcRole-${problem.role}`) || $("lcLayer")); return; }
    const title = $("lcTitle").value.trim();
    if (!title) { lcRefuse("Give the locator a title.", $("lcTitle")); return; }
    lcBusy = true;
    button.setAttribute("aria-disabled", "true");
    lcSay("Saving and building the locator's index again…");
    const id = lcEditing.id;
    try {
      const answer = await lcJson(`/content/locators/${encodeURIComponent(id)}`, {
        method: "POST", headers: lcHeaders(true),
        body: JSON.stringify({ title, folder: layer.folder || null, service: layer.service, layer: layer.layerIndex, fields: chosen }),
      });
      lcBusy = false;
      lcEditing = null;
      $("addItem").close();
      // The item page drawn again from the server; once its locator section is there, the cursor goes back to Edit fields
      // and the sentence is said in its status line (lcItem reads lcAfterEdit).
      lcAfterEdit = answer.warning ? `Saved, but the index was not built: ${answer.warning}` : `Saved. ${lcIndexLine(answer.locator.index)}`;
      // eslint-disable-next-line no-undef
      if (typeof showDocumentItem === "function") await showDocumentItem(id);
      // The same item drawn again keeps its locator section (console.js), so the section is drawn here, from the server.
      // eslint-disable-next-line no-undef
      const doc = typeof docOpen !== "undefined" && docOpen && docOpen.id === id ? docOpen : { id, kind: "locator", sharing: "private", groups: [] };
      await lcItem(doc, $("docLocator"));
    } catch (e) {
      lcBusy = false;
      button.removeAttribute("aria-disabled");
      lcRefuse(`Not saved: ${e.message}.`, button);
    }
  }

  /** Opens the locator form on a locator's item page to change its layer, fields or title (D-528). */
  function lcEdit(button) {
    const box = button.closest("[data-lc-id]");
    const locator = box && box.lcLocator;
    if (!locator) return;
    // eslint-disable-next-line no-undef
    if (typeof addItemOpener !== "undefined") addItemOpener = button;
    lcDraw({ id: box.dataset.lcId, title: box.dataset.lcTitle || locator.title, source: locator.source, fields: locator.fields });
    $("addItem").showModal();
    $("lcLayer").focus();
  }

  function lcTry(locator, warning, said) {
    lcStyle();
    lcTrying = locator;
    $("addItemTitle").textContent = `Try ${locator.title}`;
    const points = locator.index && locator.index.points ? `${Number(locator.index.points).toLocaleString("en-US")} address points. ` : "";
    $("addItemBody").innerHTML = `
      <p class="hint">${lcEscape(points)}Type an address the way people write it — misspelled, abbreviated, Turkish or
        English. Each candidate shows the score out of 100 the locator gives it. ${warning ? lcEscape(warning) : ""}</p>
      <p class="hint lc-address">Its address: <code>${lcEscape(locator.url)}</code>. Shared with:
        ${lcEscape(lcSharingLabel(locator.sharing))} — <a href="#/item/${encodeURIComponent(locator.id)}" id="lcItemLink">open its page</a>
        to share it, rebuild it or delete it.</p>
      ${lcTryMarkup("lc")}`;
    $("addItemFoot").innerHTML = `
      <button type="button" class="ghost" id="lcToList">All locators</button>
      <span class="fill"></span>
      <button type="button" class="primary" id="lcDone">Done</button>`;
    $("lcQuery").focus();
    // The status region is on the page before its sentence, so a screen reader says it.
    if (said) setTimeout(() => { if ($("lcTrySays")) $("lcTrySays").textContent = said; }, 150);
  }

  // ---------- the item page ----------

  /** A date and time as the item page writes them. */
  const lcWhen = value => {
    const at = new Date(value);
    return Number.isNaN(at.getTime()) ? "" : `${at.toLocaleDateString(undefined, { year: "numeric", month: "short", day: "numeric" })}, ${
      at.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" })}`;
  };

  function lcIndexLine(state) {
    if (!state || state.state === "none") return "Not built on this server yet; the first search builds it.";
    if (state.state === "building" || state.rebuilding) return "Building…";
    if (state.state === "failed") return `The last build failed: ${state.error || "the server did not say why"}.`;
    return `${Number(state.points).toLocaleString("en-US")} address points, ${Number(state.streets).toLocaleString("en-US")} streets; built ${lcWhen(state.builtAt)}${
      state.buildMilliseconds >= 100 ? ` in ${(state.buildMilliseconds / 1000).toFixed(1)} s` : " in under 0.1 s"}.`;
  }

  /** Fills a locator's item page section: what it is built from, its index, Rebuild, and a try box. */
  async function lcItem(doc, box) {
    if (!box) return;
    box.hidden = true;
    box.innerHTML = "";
    if (!doc || doc.kind !== "locator") return;
    lcStyle();
    let locator;
    try {
      locator = await lcJson(`/content/locators/${encodeURIComponent(doc.id)}`);
    } catch (e) {
      box.innerHTML = `<h3>Locator</h3><p class="bad-inline">Its definition could not be read: ${lcEscape(e.message)}.</p>`;
      box.hidden = false;
      return;
    }
    const source = locator.source || {};
    const service = `${source.folder ? source.folder + "/" : ""}${source.service || ""}`;
    // D-529: who may use the locator and may not open its layer — said to whoever manages it, who chose its sharing.
    lcSource = locator.sourceSharing ? { id: doc.id, layer: service, sharing: locator.sourceSharing } : null;
    const wider = lcSource ? lcBeyondSentence(lcBeyond({ sharing: doc.sharing, groups: doc.groups || [] }, lcSource.sharing, lcMultiTenant()), service) : "";
    const roles = lcRoles.filter(r => locator.fields && locator.fields[r.role])
      .map(r => `${lcEscape(r.label)}: <code>${lcEscape(locator.fields[r.role])}</code>`).join("<br>");
    box.innerHTML = `
      <h3>Locator</h3>
      <dl class="lc-facts">
        <dt>Service URL</dt><dd><code class="lc-url">${lcEscape(locator.url).replace(/\//g, "/<wbr>")}</code>
          <button type="button" class="tiny" data-copy="${lcEscape(locator.url)}" data-copied="The locator's URL is on the clipboard."
            aria-label="Copy the locator's URL">Copy</button></dd>
        <dt>Source layer</dt><dd><a href="#/service/${lcEscape(service)}">${lcEscape(service)}</a>, layer ${lcEscape(String(source.layer ?? ""))}</dd>
        <dt>Fields</dt><dd>${roles || "—"}</dd>
        <dt>Index</dt><dd id="lcItemIndex">${lcEscape(lcIndexLine(locator.index))}</dd>
      </dl>
      ${wider ? `<p class="warn-inline lc-wider" id="lcItemWider" role="note">${lcEscape(wider)}</p>` : ""}
      ${locator.mayManage ? `<button type="button" id="lcEdit">Edit fields</button>
        <button type="button" id="lcRebuild" aria-describedby="lcItemSays">Rebuild</button>
        <span class="hint">Reads the layer again now. A hosted layer's locator is rebuilt on its own when the layer changes.</span>` : ""}
      <p class="hint" id="lcItemSays" role="status" aria-live="polite"></p>
      <h3 id="lcItemTryHead" tabindex="-1">Try an address</h3>
      ${lcTryMarkup("lcItem")}`;
    box.dataset.lcUrl = locator.url;
    box.dataset.lcId = doc.id;
    box.dataset.lcTitle = doc.title || locator.title;
    box.lcLocator = locator;
    box.hidden = false;
    if (lcAfterEdit && $("lcEdit")) {
      const said = lcAfterEdit;
      lcAfterEdit = null;
      $("lcEdit").focus();
      setTimeout(() => { if ($("lcItemSays")) $("lcItemSays").textContent = said; }, 150);
    }
  }

  async function lcRebuild(button) {
    if (button.getAttribute("aria-disabled") === "true") return;
    const box = button.closest("[data-lc-id]");
    const says = $("lcItemSays");
    button.setAttribute("aria-disabled", "true");
    says.textContent = "Rebuilding…";
    try {
      const locator = await lcJson(`/content/locators/${encodeURIComponent(box.dataset.lcId)}/rebuild`, { method: "POST", headers: lcHeaders() });
      $("lcItemIndex").textContent = lcIndexLine(locator.index);
      says.textContent = `Rebuilt: ${lcIndexLine(locator.index)}`;
    } catch (e) {
      says.textContent = `Not rebuilt: ${e.message}.`;
    }
    button.removeAttribute("aria-disabled");
  }

  /** Whether the server holds several organizations, as console.js knows it; true when it cannot say. */
  // eslint-disable-next-line no-undef
  const lcMultiTenant = () => (typeof isMultiTenant === "function" ? !!isMultiTenant() : true);

  /** The locator item page's source layer and its sharing, which the share dialog compares its choice with. */
  let lcSource = null;

  /** The document the share dialog is open for. */
  let lcShareDoc = null;

  /** The share dialog's choice, in the words lcBeyond reads. */
  function lcShareChoice() {
    return {
      sharing: (document.querySelector('input[name="docShareScope"]:checked') || {}).value || "private",
      // Until the dialog's group list has arrived, the groups it is saved with are the ones it has.
      groups: document.querySelector("[data-doc-group]")
        ? [...document.querySelectorAll("[data-doc-group]:checked")].map(b => b.dataset.docGroup)
        : (lcShareDoc && lcShareDoc.groups) || [],
    };
  }

  function lcShareSay() {
    const warn = $("lcShareWarn");
    if (!warn || !lcSource) return;
    const sentence = lcBeyondSentence(lcBeyond(lcShareChoice(), lcSource.sharing, lcMultiTenant()), lcSource.layer);
    // Said again only when it changed, since the region is read out.
    if (warn.textContent !== sentence) warn.textContent = sentence;
  }

  /**
   * Called by console.js once the share dialog is open for a locator: a line, in a region with aria-live that is in the
   * dialog before it speaks, saying who the choice on screen would let use the locator without opening its layer.
   */
  function lcShareWarning(doc) {
    const body = $("docShareBody");
    if (!body || !doc || doc.kind !== "locator" || !lcSource || lcSource.id !== doc.id || $("lcShareWarn")) return;
    lcShareDoc = doc;
    const warn = document.createElement("p");
    warn.id = "lcShareWarn";
    warn.className = "warn-inline lc-wider";
    warn.setAttribute("aria-live", "polite");
    body.insertBefore(warn, $("docShareSays"));
    // The dialog's groups arrive later; a change to any choice says the line again.
    if (!body.dataset.lcListens) { body.dataset.lcListens = "1"; body.addEventListener("change", lcShareSay); }
    setTimeout(lcShareSay, 150);
  }

  root.GraticulaLocatorStudio.lcItem = lcItem;
  root.GraticulaLocatorStudio.lcShareWarning = lcShareWarning;

  /** The item page's warning again, for the sharing the document has now — after a share is saved (D-529). */
  function lcRefresh(doc) {
    const box = $("docLocator");
    if (!box || !doc || doc.kind !== "locator" || !lcSource || lcSource.id !== doc.id || box.dataset.lcId !== doc.id) return;
    const sentence = lcBeyondSentence(lcBeyond({ sharing: doc.sharing, groups: doc.groups || [] }, lcSource.sharing, lcMultiTenant()), lcSource.layer);
    let line = $("lcItemWider");
    if (!line && sentence) {
      line = document.createElement("p");
      line.id = "lcItemWider";
      line.className = "warn-inline lc-wider";
      line.setAttribute("role", "note");
      box.querySelector(".lc-facts")?.after(line);
    }
    if (line) line.textContent = sentence;
  }

  root.GraticulaLocatorStudio.lcRefresh = lcRefresh;

  document.addEventListener("change", event => {
    if (event.target instanceof Element && event.target.id === "lcLayer") lcChooseLayer();
  });

  document.addEventListener("submit", event => {
    const form = event.target instanceof Element ? event.target.closest("form[data-lc-try]") : null;
    if (!form) return;
    event.preventDefault();
    const p = form.dataset.lcTry;
    const url = p === "lc" ? lcTrying && lcTrying.url : form.closest("[data-lc-url]") && form.closest("[data-lc-url]").dataset.lcUrl;
    if (url) lcFind(p, url);
  });

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindLocator, #lcBack, #lcCancel, #lcCreate, #lcSaveEdit, #lcEdit, #lcToList, #lcDone, .lc-try, #lcRebuild, #lcItemTryGo, #lcItemLink, .lc-open") : null;
    if (!t) return;
    if (t.id === "kindLocator" || t.id === "lcToList") lcDraw(null);
    else if (t.id === "lcBack") {
      // The New item dialog's first screen, which console.js draws.
      if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } // eslint-disable-line no-undef
    } else if (t.id === "lcCancel" || t.id === "lcDone") $("addItem").close();
    else if (t.id === "lcCreate") lcCreate(t);
    else if (t.id === "lcSaveEdit") lcSaveEdit(t);
    else if (t.id === "lcEdit") lcEdit(t);
    else if (t.id === "lcRebuild") lcRebuild(t);
    else if (t.id === "lcItemTryGo") {
      // The page's main task: the try box, in view, with the cursor in it.
      const query = $("lcItemQuery");
      if (query) { query.scrollIntoView({ block: "center" }); query.focus(); }
    }
    else if (t.id === "lcItemLink" || t.classList.contains("lc-open")) $("addItem").close();
    else if (t.classList.contains("lc-try")) {
      const found = ($("lcList").lcLocators || []).find(l => l.id === t.dataset.lc);
      if (found) lcTry(found);
    }
  });
})(typeof globalThis !== "undefined" ? globalThis : this);
