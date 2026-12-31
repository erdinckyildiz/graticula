/* ---- Network analysis services — ADR-322 §5.3 and §5.8 ------------------------------------------------------------
 * Three places.
 *
 *   New item › Network analysis service: a line layer, the fields that say how fast each street is, which way it may be
 *   driven and what it is called; published, it answers at /rest/services/Network/{name}/NAServer. The services already
 *   published are listed under the form, whatever the form could draw, as a convenience: their home is Content.
 *
 *   Content › the item page (D-511): a network service is a document item of the type ArcGIS calls a Network Analysis
 *   Service, so Content lists it, the portal's search finds it and the item page shares and deletes it as it does any
 *   other item. netItem draws what is its own on that page: its address, its layer, its mapping, its network, Rebuild.
 *
 *   Server › Utilities › Routing service: the network service the portal names to its clients as route, closestFacility
 *   and serviceArea, beside the geometry service.
 *
 * A classic script: it shares console.js's global namespace, so every name here starts with `net`, and it uses
 * console.js's `$`, `h` and `api`, which exist by the time any of the three is drawn.
 */

/** The last answer of GET /content/network-services. */
let netAnswer = { services: [], mayPublish: false, mayChoose: false, chosen: null };

/** The line layers the caller may build from, read once per dialog. */
let netLayers = [];

/** The fields of the layer picked, as the server listed them: name, alias, type, numeric. */
let netFields = [];

/** True while a publish or a save is in flight, so a second press does nothing and the button keeps its focus. */
let netBusy = false;

/** Says something in a status line, read out because the line is aria-live; `tone` is "bad", "good" or nothing. */
function netSay(id, text, tone = "") {
  const line = $(id);
  if (!line) return;
  // Emptied first, so the same sentence twice is announced twice.
  line.textContent = "";
  line.classList.toggle("bad-inline", tone === "bad" || tone === true);
  line.classList.toggle("netgood", tone === "good");
  if (text) setTimeout(() => { line.textContent = text; }, 30);
}

/** Options for a field select: none, then the fields that may fill it. */
function netFieldOptions(fields, numeric, picked) {
  const usable = fields.filter(f => !numeric || f.numeric);
  return `<option value="">None</option>` + usable
    .map(f => `<option value="${h(f.name)}"${f.name === picked ? " selected" : ""}>${h(f.alias && f.alias !== f.name ? `${f.alias} (${f.name})` : f.name)}</option>`)
    .join("");
}

/** A field whose name suggests it is the one asked for, so a layer from OpenStreetMap or a city's streets fills itself. */
function netGuess(fields, numeric, patterns) {
  const usable = fields.filter(f => !numeric || f.numeric);
  for (const p of patterns) {
    const hit = usable.find(f => p.test(f.name));
    if (hit) return hit.name;
  }
  return "";
}

/** What kind of value a field holds, in words, for a refusal. */
function netHolds(field) {
  const type = String((field && field.type) || "").toLowerCase();
  return type === "text" ? "text" : type === "date" ? "dates" : type === "boolean" ? "yes or no" : field && field.numeric ? "numbers" : "values that are not numbers";
}

/**
 * The form checked before it is sent, in plain words, with the control to fix: null when it may be sent. The server
 * checks the same and more; this says the common mistakes without a round trip.
 */
function netCheck(form, fields) {
  const named = n => fields.find(f => f.name === n);
  if (!/^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$/.test(form.name || "")) {
    return { field: "netName", text: "Give the service a name of letters, digits, _ and -, starting with a letter or digit. It becomes part of its address." };
  }
  for (const [key, control, label] of [["speedField", "netSpeed", "speed"], ["minutesField", "netMinutes", "travel-time"]]) {
    const f = form.mapping[key] && named(form.mapping[key]);
    if (f && !f.numeric) return { field: control, text: `The ${label} field must hold numbers; ${f.name} holds ${netHolds(f)}. Choose another.` };
  }
  if (form.mapping.speedField && form.mapping.minutesField) {
    return { field: "netMinutes", text: "Choose a speed field or a travel-time field, not both: a street's time comes from one of them." };
  }
  const d = form.mapping.defaultSpeedKmh;
  if (d !== null && d !== undefined && !(d > 0 && d <= 300)) {
    return { field: "netDefault", text: "The speed of a street with neither must be a number above 0 and at most 300 km/h." };
  }
  return null;
}

/** A refusal from the server, said in Studio's words, with the control it is about; the server's own sentence otherwise. */
function netRefusal(message, fields) {
  const m = String(message || "");
  const named = n => fields.find(f => f.name.toLowerCase() === String(n).toLowerCase());
  const controls = { speedField: ["netSpeed", "speed"], minutesField: ["netMinutes", "travel-time"], oneWayField: ["netOneway", "one-way"], nameField: ["netStreet", "street name"] };
  let hit;
  if (/already exists/i.test(m)) return { field: "netName", text: "A network service already has that name. Choose another." };
  if (/cannot name a network service/i.test(m)) {
    return { field: "netName", text: "Give the service a name of letters, digits, _ and -, starting with a letter or digit. It becomes part of its address." };
  }
  if ((hit = /^(speedField|minutesField) names '([^']+)', which is not a number/.exec(m))) {
    const [control, label] = controls[hit[1]];
    return { field: control, text: `The ${label} field must hold numbers; ${hit[2]} holds ${netHolds(named(hit[2]))}. Choose another.` };
  }
  if ((hit = /^(speedField|minutesField|oneWayField|nameField) names '([^']+)', which the layer does not have/.exec(m))) {
    const [control, label] = controls[hit[1]];
    return { field: control, text: `The layer no longer has a field called ${hit[2]}. Choose another ${label} field.` };
  }
  if (/minutesField or speedField, not both/.test(m)) {
    return { field: "netMinutes", text: "Choose a speed field or a travel-time field, not both: a street's time comes from one of them." };
  }
  if (/defaultSpeedKmh/.test(m)) return { field: "netDefault", text: "The speed of a street with neither must be a number above 0 and at most 300 km/h." };
  if (/no lines/i.test(m)) return { field: "netLayer", text: "This layer has no lines to build a network from. Choose another, or add streets to it first." };
  if (/not a line layer/i.test(m)) return { field: "netLayer", text: "That layer is not a line layer you can read. Choose another." };
  return { field: "netSays", text: `It was not published: ${m}` };
}

/** What picking a layer found, as a sentence; `usable` is false when it cannot be published from. */
function netLinesSentence(answer, fieldCount) {
  const n = Number(answer.lines || 0);
  if (n === 0) return { usable: false, text: "This layer has no lines yet. Choose another, or add streets to it first." };
  const count = `${n.toLocaleString("en")}${answer.linesAtLeast ? " or more" : ""}`;
  return { usable: true, text: `${count} lines and ${fieldCount} fields to choose from. Check the guesses, then publish.` };
}

/** What a publish answered, as a sentence: the counts, and anything the publisher should fix. The address is a link beside it. */
function netReportSentence(made) {
  const r = made.report || {};
  const loose = r.parts > 1
    ? ` The streets fall into ${r.parts} unconnected parts; the largest has ${r.largestPart} of the ${r.edges}, and a stop in another part cannot reach a stop in it.`
    : "";
  const unknown = r.unknownOneWay ? ` ${r.unknownOneWay} one-way values were not recognised and are driven both ways.` : "";
  const skipped = r.skippedNoShape ? ` ${r.skippedNoShape} rows had no line and were left out.` : "";
  const time = r.hasTime ? "" : " No street has a speed or a time, so it answers by distance only.";
  return `Published ${made.title || made.name}: ${r.edges} streets, ${r.junctions} junctions.${loose}${unknown}${skipped}${time}`;
}

/** A published service's line in the list: its title, then its name when that differs, its sharing and its layer. */
function netRowFacts(s) {
  return [s.title !== s.name ? s.name : "", netScope(s.sharing), s.layer ? s.layer.title : ""].filter(Boolean).join(" · ");
}

/** A sharing scope in the words the Share dialog and the pills use: console.js's SCOPE_WORDS where it is loaded. */
function netScope(value) {
  const words = typeof SCOPE_WORDS !== "undefined" ? SCOPE_WORDS // eslint-disable-line no-undef
    : { private: "Owner only", group: "Groups", organization: "Organization", allorganizations: "All organizations", public: "Everyone (public)" };
  return words[String(value || "private").toLowerCase()] || value;
}

/** A button that refuses a press without losing focus, because a disabled button drops it to the page. */
function netHold(button, busy) {
  if (!button) return;
  if (busy) button.setAttribute("aria-disabled", "true"); else button.removeAttribute("aria-disabled");
}

// ------------------------------------------------------------------ New item › Network analysis service

async function netDraw() {
  $("addItemTitle").textContent = "New network analysis service";
  $("addItemBody").innerHTML = `
    <div id="netMain"><p class="hint">Reading the line layers you can use&hellip;</p></div>
    <p class="hint netsays" id="netSays" role="status" aria-live="polite" tabindex="-1"></p>
    <div id="netMade"></div>
    <div id="netPublished"></div>`;
  $("addItemFoot").innerHTML = `
    <button type="button" class="ghost" id="netBack">Back</button>
    <span class="fill"></span>
    <button type="button" class="ghost" id="netCancel">Cancel</button>
    <button type="button" class="primary" id="netPublish" aria-disabled="true">Publish</button>`;
  $("netBack").focus();
  netFields = [];

  try {
    const [answer, layers] = await Promise.all([
      api("/content/network-services"),
      api("/content/network-services/layers"),
    ]);
    netAnswer = answer || netAnswer;
    netLayers = (layers && layers.layers) || [];
  } catch (e) {
    $("netMain").innerHTML = "";
    netSay("netSays", `The line layers could not be read: ${e.message}`, "bad");
    return;
  }

  // The list is drawn whatever the form can be: a member who may not publish still finds what is there.
  netDrawPublished();

  if (!netAnswer.mayPublish) {
    $("netMain").innerHTML = `<p class="hint">Your role does not include publishing hosted feature layers, which a network
      analysis service needs. An administrator can change your role.</p>`;
    return;
  }

  if (netLayers.length === 0) {
    $("netMain").innerHTML = `<p class="hint">There is no line layer you can read. Publish your streets as a feature layer
      first — a shapefile, a GeoPackage or a PostGIS table of lines — and come back.</p>`;
    return;
  }

  $("netMain").innerHTML = `
    <p class="hint">Routes, service areas and closest facilities over the streets of a line layer. Lines that share an end
      are joined; a street is driven at the speed in its field, or at a speed you give. ArcGIS clients find it as a network
      analysis service, and it is kept in Content as an item you share like any other.</p>
    <div class="stacked"><label for="netLayer">Streets</label>
      <select id="netLayer">
        <option value="">Choose a line layer</option>
        ${netLayers.map(l => `<option value="${h(l.id)}">${h(l.title)} — ${h(l.folder ? `${l.folder}/` : "")}${h(l.service)}/${l.index}</option>`).join("")}
      </select></div>
    <div id="netFields"></div>
    <div class="stacked"><label for="netName">Service name</label>
      <input type="text" id="netName" maxlength="40" autocomplete="off" spellcheck="false" aria-describedby="netNameHint">
      <span class="hint" id="netNameHint">Letters, digits, _ and -. It is part of the address.</span></div>
    <div class="stacked"><label for="netTitle">Title</label>
      <input type="text" id="netTitle" maxlength="250" autocomplete="off" aria-describedby="netTitleHint">
      <span class="hint" id="netTitleHint">Leave it empty to use the service name.</span></div>`;
  $("netLayer").focus();
}

/** The field choices for the layer picked, guessed from their names; the layer select itself is not redrawn. */
async function netLayerPicked() {
  const id = $("netLayer").value;
  const box = $("netFields");
  netHold($("netPublish"), true);
  box.innerHTML = "";
  netFields = [];
  if (!id) { netSay("netSays", ""); return; }
  netSay("netSays", "Reading the layer…");

  let answer;
  try {
    answer = (await api(`/content/network-services/layers/${encodeURIComponent(id)}`)) || {};
  } catch (e) {
    netSay("netSays", `The layer could not be read: ${e.message}`, "bad");
    return;
  }
  if ($("netLayer").value !== id) return;   // another layer was picked meanwhile
  const fields = answer.fields || [];
  const lines = netLinesSentence(answer, fields.length);
  if (!lines.usable) {
    $("netLayer").setAttribute("aria-invalid", "true");
    netSay("netSays", lines.text, "bad");
    return;
  }
  $("netLayer").removeAttribute("aria-invalid");
  netFields = fields;

  const speed = netGuess(fields, true, [/^maxspeed$/i, /speed/i, /^kmh$/i, /^mph$/i, /hiz/i]);
  const minutes = speed ? "" : netGuess(fields, true, [/^minutes$/i, /travel_?time/i, /dakika/i, /^time$/i]);
  const oneway = netGuess(fields, false, [/^oneway$/i, /one_?way/i, /tek_?yon/i]);
  const name = netGuess(fields, false, [/^name$/i, /street/i, /^ad$/i, /sokak/i, /cadde/i, /label/i]);
  box.innerHTML = `
    <fieldset class="netfields"><legend>How the streets are driven</legend>
      <div class="stacked"><label for="netSpeed">Speed field</label>
        <select id="netSpeed" aria-describedby="netSpeedHint">${netFieldOptions(fields, true, speed)}</select>
        <span class="hint" id="netSpeedHint">A number per street. Choose this or a travel-time field, not both.</span></div>
      <div class="stacked"><label for="netUnits">Speed field is in</label>
        <select id="netUnits"><option value="kmh">km/h</option><option value="mph">mph</option></select></div>
      <div class="stacked"><label for="netMinutes">Travel-time field, in minutes</label>
        <select id="netMinutes">${netFieldOptions(fields, true, minutes)}</select></div>
      <div class="stacked"><label for="netDefault">Speed of a street with neither, in km/h</label>
        <input type="number" id="netDefault" min="1" max="300" step="1" inputmode="numeric" aria-describedby="netDefaultHint">
        <span class="hint" id="netDefaultHint">Always km/h, whichever unit the speed field is in. Leave empty to answer by
          distance only when no street has a time.</span></div>
      <div class="stacked"><label for="netOneway">One-way field</label>
        <select id="netOneway" aria-describedby="netOnewayHint">${netFieldOptions(fields, false, oneway)}</select>
        <span class="hint" id="netOnewayHint">FT or yes: only along the line as drawn. TF or -1: only against it. Anything else: both ways.</span></div>
      <div class="stacked"><label for="netStreet">Street name field</label>
        <select id="netStreet" aria-describedby="netStreetHint">${netFieldOptions(fields, false, name)}</select>
        <span class="hint" id="netStreetHint">Used in directions.</span></div>
    </fieldset>`;
  const layer = netLayers.find(l => l.id === id);
  if (layer && !$("netName").value) $("netName").value = String(layer.service || "").replace(/[^A-Za-z0-9_-]/g, "_").slice(0, 32) + "_network";
  netHold($("netPublish"), false);
  netSay("netSays", lines.text);
}

/** Puts the reader on what to fix: the control a refusal is about, marked invalid, or the status line. */
function netFocusRefusal(refusal) {
  const control = $(refusal.field);
  if (refusal.field !== "netSays" && control) control.setAttribute("aria-invalid", "true");
  netSay("netSays", refusal.text, "bad");
  (control || $("netSays")).focus();
}

async function netPublish(button) {
  if (netBusy) return;
  if (button.getAttribute("aria-disabled") === "true") {
    // Nothing to publish yet: say what is missing where the reader is, rather than a button that does nothing.
    // A layer already said to have no lines keeps that sentence; the reader is only put back on the select.
    const layer = $("netLayer");
    if (layer) {
      if (!layer.value) netSay("netSays", "Choose a line layer first.", "bad");
      layer.focus();
    }
    return;
  }
  for (const id of ["netName", "netSpeed", "netMinutes", "netDefault", "netOneway", "netStreet", "netLayer"]) $(id)?.removeAttribute("aria-invalid");
  const fallback = $("netDefault").value.trim();
  const form = {
    name: $("netName").value.trim(),
    title: $("netTitle").value.trim(),
    layer: $("netLayer").value,
    mapping: {
      speedField: $("netSpeed").value || null,
      speedUnits: $("netUnits").value,
      minutesField: $("netMinutes").value || null,
      oneWayField: $("netOneway").value || null,
      nameField: $("netStreet").value || null,
      defaultSpeedKmh: fallback ? Number(fallback) : null,
    },
  };
  const wrong = netCheck(form, netFields);
  if (wrong) { netFocusRefusal(wrong); return; }

  netBusy = true;
  netHold(button, true);
  $("netMade").innerHTML = "";
  netSay("netSays", "Building the network…");
  try {
    const made = await api("/content/network-services", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name: form.name, title: form.title || form.name, layer: form.layer, mapping: form.mapping }),
    });
    netSay("netSays", netReportSentence(made), "good");
    $("netMade").innerHTML = `<p class="netmade"><a href="#/item/${encodeURIComponent(made.id)}" data-net-open>Open its item page</a>
      to share it. Service URL: <a href="${h(made.url)}" target="_blank" rel="noopener">${h(made.url)}</a>
      <button type="button" class="tiny" data-copy="${h(made.url)}" data-copied="The service URL is on the clipboard."
        aria-label="Copy the service URL">Copy</button></p>`;
    $("netName").value = "";
    $("netTitle").value = "";
    netAnswer = (await api("/content/network-services").catch(() => null)) || netAnswer;
    netDrawPublished();
    $("netSays").focus();
  } catch (e) {
    netFocusRefusal(netRefusal(e.message, netFields));
  } finally {
    netBusy = false;
    netHold(button, false);
    if (document.activeElement === document.body) $("netSays")?.focus();
  }
}

/** The services already published, each opening its item, with its address, Rebuild and Delete where the caller may. */
function netDrawPublished() {
  const box = $("netPublished");
  if (!box) return;
  const kept = document.activeElement && box.contains(document.activeElement) ? document.activeElement.dataset.netKey : null;
  const services = netAnswer.services || [];
  box.innerHTML = services.length === 0 ? "" : `
    <h4 id="netPublishedTitle" tabindex="-1">Published network services</h4>
    <p class="hint">Each is an item in Content, where it is shared and deleted like any other.</p>
    <ul class="netlist">${services.map(s => `
      <li>
        <span class="netname"><a href="#/item/${encodeURIComponent(s.id)}" data-net-open data-net-key="o:${h(s.name)}"><b translate="no">${h(s.title)}</b></a>
          <span class="val">· ${h(netRowFacts(s))}</span></span>
        <span class="netrow">
          <a href="${h(s.url)}" target="_blank" rel="noopener" data-net-key="u:${h(s.name)}">Service URL</a>
          <button type="button" class="tiny" data-copy="${h(s.url)}" data-copied="The service URL is on the clipboard."
            aria-label="Copy the service URL of ${h(s.title)}" data-net-key="c:${h(s.name)}">Copy</button>
          ${s.mayChange ? `<button type="button" class="tiny" data-net-rebuild="${h(s.name)}" data-net-key="r:${h(s.name)}">Rebuild</button>
          <button type="button" class="tiny danger" data-net-delete="${h(s.name)}" data-net-key="d:${h(s.name)}">Delete</button>` : ""}
        </span>
      </li>`).join("")}</ul>`;
  // Focus stays where it was across the redraw; a deleted row's button gives it to the heading.
  if (kept) {
    const again = box.querySelector(`[data-net-key="${CSS.escape(kept)}"]`);
    (again || $("netPublishedTitle") || $("netLayer") || $("netSays")).focus();
  }
}

async function netRebuild(name, says = "netSays") {
  netSay(says, `Rebuilding ${name}…`);
  try {
    const r = (await api(`/content/network-services/${encodeURIComponent(name)}/rebuild`, { method: "POST" })).report || {};
    netSay(says, `${name} rebuilt from its layer: ${r.edges} streets, ${r.junctions} junctions.`, "good");
    return r;
  } catch (e) {
    netSay(says, `${name} was not rebuilt: ${e.message}`, "bad");
    return null;
  }
}

/** The sentence a delete confirmation adds when the service is the portal's routing service, or nothing. */
function netChosenWarning(name, chosen) {
  return name && name === chosen
    ? ` It is the portal's routing service: until another is chosen in System › Utility services, ArcGIS clients are offered none.`
    : "";
}

/** For console.js's delete confirmation on the item page: the warning when this item is the chosen routing service. */
function netDeleteWarning(doc) {
  if (!doc || doc.kind !== "networkservice") return "";
  const service = (netAnswer.services || []).find(s => s.id === doc.id);
  return service ? netChosenWarning(service.name, netAnswer.chosen) : "";
}

async function netDelete(name) {
  if (!confirm(`Delete the network service ${name}? Its line layer is kept. It goes to the recycle bin.${netChosenWarning(name, netAnswer.chosen)}`)) return;
  try {
    await api(`/content/network-services/${encodeURIComponent(name)}`, { method: "DELETE" });
    netAnswer = (await api("/content/network-services").catch(() => null)) || netAnswer;
    netDrawPublished();
    netSay("netSays", `${name} was deleted. The recycle bin keeps it.`, "good");
  } catch (e) {
    netSay("netSays", `${name} was not deleted: ${e.message}`, "bad");
  }
}

// ------------------------------------------------------------------ Content › the item page (D-511)

/** A mapping, as the lines of the item page's list. */
function netMappingFacts(m) {
  m = m || {};
  const units = m.speedUnits === "mph" ? "mph" : "km/h";
  return [
    ["Speed field", m.speedField ? `${m.speedField} (${units})` : "None"],
    ["Travel-time field", m.minutesField ? `${m.minutesField} (minutes)` : "None"],
    ["Speed of a street with neither", m.defaultSpeedKmh ? `${m.defaultSpeedKmh} km/h` : "None: by distance only"],
    ["One-way field", m.oneWayField || "None: every street both ways"],
    ["Street name field", m.nameField || "None"],
  ];
}

/** A moment as the page says dates — console.js's day() — with the time, since a rebuild is the same day. */
function netWhen(ms) {
  const at = new Date(ms);
  const date = typeof day === "function" ? day(ms) // eslint-disable-line no-undef
    : at.toLocaleDateString(undefined, { year: "numeric", month: "short", day: "numeric" });
  return `${date}, ${at.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" })}`;
}

/** The network the server holds now, in words. */
function netNetworkFact(s) {
  const r = s.report;
  if (!r) return "Not built since the server started. It is built at the first solve, or by Rebuild.";
  const parts = r.parts > 1 ? `, in ${r.parts} unconnected parts` : "";
  const when = r.builtAt ? `, built ${netWhen(r.builtAt)}` : "";
  return `${r.edges} streets, ${r.junctions} junctions${parts}${when}`;
}

/** Draws a network service's own part of its item page into `box`; hides it for any other document. */
async function netItem(doc, box) {
  if (!box) return;
  if (!doc || doc.kind !== "networkservice") { box.hidden = true; box.innerHTML = ""; delete box.dataset.netFor; return; }
  box.hidden = false;
  const first = box.dataset.netFor !== doc.id;
  if (first) {
    box.dataset.netFor = doc.id;
    box.innerHTML = `<h4>Network</h4><div id="netItemFacts"><p class="hint">Reading the network service&hellip;</p></div>
      <div class="row" id="netItemActs"></div>
      <p class="hint netsays" id="netItemSays" role="status" aria-live="polite"></p>`;
  }
  let service;
  try {
    netAnswer = (await api("/content/network-services")) || netAnswer;
    service = (netAnswer.services || []).find(s => s.id === doc.id);
  } catch (e) {
    $("netItemFacts").innerHTML = `<p class="bad-inline">The network service could not be read: ${h(e.message)}</p>`;
    return;
  }
  if (box.dataset.netFor !== doc.id) return;   // another item was opened meanwhile
  if (!service) {
    $("netItemFacts").innerHTML = `<p class="hint">This item's network service is not visible to you.</p>`;
    return;
  }
  const layer = service.layer;
  $("netItemFacts").innerHTML = `<dl class="facts2">
      <dt>Service URL</dt><dd class="docfile"><a href="${h(service.url)}" target="_blank" rel="noopener">${h(service.url)}</a>
        <button type="button" class="tiny" data-copy="${h(service.url)}" data-copied="The service URL is on the clipboard."
          aria-label="Copy the service URL">Copy</button></dd>
      <dt>Streets</dt><dd>${layer
        ? `<a href="${h(layer.url)}" target="_blank" rel="noopener" translate="no">${h(layer.title)}</a>`
        : "The layer it was built from is gone."}</dd>
      ${netMappingFacts(service.mapping).map(([k, v]) => `<dt>${h(k)}</dt><dd>${h(v)}</dd>`).join("")}
      <dt>Network</dt><dd id="netItemNetwork">${h(netNetworkFact(service))}</dd>
    </dl>`;
  if (first || !$("netItemRebuild")) {
    $("netItemActs").innerHTML = service.mayChange && layer
      ? `<button type="button" id="netItemRebuild" data-net-name="${h(service.name)}" aria-describedby="netItemSays">Rebuild</button>` : "";
  }
}

async function netItemRebuild(button) {
  if (netBusy) return;
  netBusy = true;
  netHold(button, true);
  try {
    const r = await netRebuild(button.dataset.netName, "netItemSays");
    if (r && $("netItemNetwork")) $("netItemNetwork").textContent = netNetworkFact({ report: r });
  } finally {
    netBusy = false;
    netHold(button, false);
    if (document.activeElement === document.body) button.focus();
  }
}

// ------------------------------------------------------------------ Server › Utilities › Routing service

/** Where a chosen service is shared from: a link to its item, or nothing for the operator's Valhalla. */
function netShareLink(service) {
  if (!service || !service.id) return "";
  return service.sharing === "private"
    ? `${h(service.title)} is private, so only you see it. <a href="/studio/item/${encodeURIComponent(service.id)}">Share it from its item page</a>
       with the organization for everyone.`
    : `<a href="/studio/item/${encodeURIComponent(service.id)}" translate="no">${h(service.title)}</a> is shared: ${h(netScope(service.sharing))}. Its item page changes that.`;
}

/** Draws the card from GET /content/network-services; called by console.js when Utilities is shown. */
async function netLoadChoice() {
  const card = $("netCard");
  if (!card) return;
  try {
    netAnswer = (await api("/content/network-services")) || netAnswer;
  } catch (e) {
    card.innerHTML = `<h4>Routing service</h4><p class="hint bad-inline" role="status" aria-live="polite">The network services could not be read: ${h(e.message)}</p>`;
    return;
  }
  const services = netAnswer.services || [];
  const chosen = netAnswer.chosen || "";
  card.innerHTML = `
    <h4>Routing service</h4>
    <p class="hint">The network analysis service ArcGIS clients signed in to this portal use for directions, service areas
      and the closest facility — what they read as the portal's route, serviceArea and closestFacility utility services.
      Clients see it only if they may read it. ArcGIS Enterprise has this under Organization › Settings › Utility services ›
      Directions and Routing.</p>
    <label for="netChosen" style="display:block">Network service:</label>
    <select id="netChosen" style="width:100%" aria-describedby="netChoiceSays netChoiceShare"${netAnswer.mayChoose ? "" : " disabled"}>
      <option value="">None</option>
      ${netChoiceOptions(services, netAnswer.routing, chosen)}
    </select>
    <div class="row"><button class="primary" id="netChoiceSave"${netAnswer.mayChoose ? "" : " disabled"}>Save routing service</button></div>
    <p class="hint netsays" id="netChoiceSays" role="status" aria-live="polite">${h(netChoiceSentence(netAnswer))}</p>
    <p class="hint" id="netChoiceShare">${netShareLink(services.find(s => s.name === chosen))}</p>`;
}

/** What the card says about the choice: none, the one clients use, or one that was deleted and waits in the recycle bin. */
function netChoiceSentence(answer) {
  const services = answer.services || [];
  const chosen = answer.chosen || "";
  const known = services.some(s => s.name === chosen) || (answer.routing && answer.routing.name === chosen);
  if (chosen && !known) {
    return `${chosen} was deleted and waits in the recycle bin, so clients are offered no routing service. Restore it from the recycle bin, or choose another.`;
  }
  if (chosen) return `Clients use ${chosen}.`;
  return services.length === 0 && !answer.routing
    ? "No network analysis service is published yet: Content › New item › Network analysis service makes one."
    : "Clients are offered no routing service.";
}

/**
 * Reads the services again and brings the card up to date without redrawing its select or its button, so focus stays:
 * after a save, and when the page is looked at again — a share made on the item page in another tab shows here.
 */
async function netRefreshChoice(keepSays = false) {
  const select = $("netChosen");
  if (!select) return;
  let answer;
  try {
    answer = await api("/content/network-services");
  } catch {
    return;   // the card keeps what it said; the next look tries again
  }
  if (!answer || !$("netChosen")) return;
  netAnswer = answer;
  const picked = select.value;
  const chosen = answer.chosen || "";
  select.innerHTML = `<option value="">None</option>${netChoiceOptions(answer.services || [], answer.routing, chosen)}`;
  // What the reader had picked and not yet saved stays picked.
  if ([...select.options].some(o => o.value === picked)) select.value = picked;
  const share = $("netChoiceShare");
  if (share) share.innerHTML = netShareLink((answer.services || []).find(s => s.name === chosen));
  // Said again only when it changed, since the line is read out.
  const says = $("netChoiceSays");
  const sentence = netChoiceSentence(answer);
  if (!keepSays && says && says.textContent.trim() !== sentence) netSay("netChoiceSays", sentence);
}

/** The choices after None: the network services, then the operator's Valhalla when one is configured (ADR-323). */
function netChoiceOptions(services, routing, chosen) {
  const options = services.map(s => ({ value: s.name, label: `${s.title !== s.name ? `${s.title} — ${s.name}` : s.name} · ${netScope(s.sharing)}` }));
  if (routing) options.push({ value: routing.name, label: `${routing.title} — ${routing.name} · ${netScope(routing.sharing)}` });
  // The chosen one no longer listed: deleted, so in the recycle bin. Kept as the selection so the card does not claim None.
  if (chosen && !options.some(o => o.value === chosen)) options.push({ value: chosen, label: `${chosen} · in the recycle bin` });
  return options.map(o => `<option value="${h(o.value)}"${o.value === chosen ? " selected" : ""}>${h(o.label)}</option>`).join("");
}

async function netSaveChoice(button) {
  if (netBusy) return;
  const name = $("netChosen").value || null;
  netBusy = true;
  netHold(button, true);
  try {
    const r = await api("/admin/settings/network-service", {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    });
    netAnswer.chosen = r.name;
    netSay("netChoiceSays", `Saved. ${r.note}`, "good");
    await netRefreshChoice(true);
  } catch (e) {
    netSay("netChoiceSays", `Not saved: ${e.message}`, "bad");
    $("netChosen").focus();
  } finally {
    netBusy = false;
    netHold(button, false);
    if (document.activeElement === document.body) button.focus();
  }
}

if (typeof document !== "undefined") document.addEventListener("click", event => {
  const t = event.target instanceof Element
    ? event.target.closest("#kindNetwork, #netBack, #netCancel, #netPublish, #netChoiceSave, #netItemRebuild, [data-net-rebuild], [data-net-delete], [data-net-open]")
    : null;
  if (!t) return;
  if (t.id === "kindNetwork") netDraw();
  else if (t.id === "netBack") {
    // The New item dialog's first screen, which console.js draws.
    if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } // eslint-disable-line no-undef
  } else if (t.id === "netCancel") $("addItem").close();
  else if (t.id === "netPublish") netPublish(t);
  else if (t.id === "netChoiceSave") netSaveChoice(t);
  else if (t.id === "netItemRebuild") netItemRebuild(t);
  else if (t.dataset.netRebuild) netRebuild(t.dataset.netRebuild);
  else if (t.dataset.netDelete) netDelete(t.dataset.netDelete);
  else if (t.hasAttribute("data-net-open")) $("addItem")?.close();   // the link navigates; the dialog gets out of its way
});

if (typeof document !== "undefined") document.addEventListener("change", event => {
  if (!(event.target instanceof Element)) return;
  if (event.target.id === "netLayer") netLayerPicked();
  else if (/^net(Speed|Minutes|Oneway|Street)$/.test(event.target.id)) event.target.removeAttribute("aria-invalid");
});

if (typeof document !== "undefined") document.addEventListener("input", event => {
  if (event.target instanceof Element && (event.target.id === "netName" || event.target.id === "netDefault")) event.target.removeAttribute("aria-invalid");
});

// A share or a delete made on the item page, in this tab or another, reaches the card when it is looked at again.
if (typeof document !== "undefined") {
  document.addEventListener("visibilitychange", () => { if (document.visibilityState === "visible") netRefreshChoice(); });
  window.addEventListener("focus", () => netRefreshChoice());
}

// For tests under node: the pure helpers, without a document.
if (typeof module !== "undefined" && module.exports) {
  module.exports = {
    netGuess, netFieldOptions, netReportSentence, netChoiceOptions, netCheck, netRefusal, netLinesSentence, netRowFacts,
    netMappingFacts, netNetworkFact, netShareLink, netScope, netChoiceSentence, netChosenWarning, netWhen,
  };
}
