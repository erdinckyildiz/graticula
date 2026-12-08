/* ---- Network analysis services — ADR-322 §5.3 and §5.8 ------------------------------------------------------------
 * Two screens.
 *
 *   New item › Network analysis service: a line layer, the fields that say how fast each street is, which way it may be
 *   driven and what it is called; published, it answers at /rest/services/Network/{name}/NAServer. The services already
 *   published are listed under the form with Rebuild and Delete, because this is the one place Studio shows them.
 *
 *   Server › Utilities › Routing service: the network service the portal names to its clients as route, closestFacility
 *   and serviceArea, beside the geometry service.
 *
 * A classic script: it shares console.js's global namespace, so every name here starts with `net`, and it uses
 * console.js's `$`, `h` and `api`, which exist by the time either screen is drawn.
 */

/** The last answer of GET /content/network-services. */
let netAnswer = { services: [], mayPublish: false, mayChoose: false, chosen: null };

/** The line layers the caller may build from, read once per dialog. */
let netLayers = [];

/** Says something in a status line, read out because the line is aria-live; `bad` marks a refusal. */
function netSay(id, text, bad = false) {
  const line = $(id);
  if (!line) return;
  // Emptied first, so the same sentence twice is announced twice.
  line.textContent = "";
  line.classList.toggle("bad-inline", !!bad);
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

// ------------------------------------------------------------------ New item › Network analysis service

async function netDraw() {
  $("addItemTitle").textContent = "New network analysis service";
  $("addItemBody").innerHTML = `<p class="hint" id="netSays" role="status" aria-live="polite">Reading the line layers you can use&hellip;</p>`;
  $("addItemFoot").innerHTML = `
    <button type="button" class="ghost" id="netBack">Back</button>
    <span class="fill"></span>
    <button type="button" class="ghost" id="netCancel">Cancel</button>
    <button type="button" class="primary" id="netPublish" disabled>Publish</button>`;
  $("netBack").focus();

  try {
    const [answer, layers] = await Promise.all([
      api("/content/network-services"),
      api("/content/network-services/layers"),
    ]);
    netAnswer = answer || netAnswer;
    netLayers = (layers && layers.layers) || [];
  } catch (e) {
    netSay("netSays", `The line layers could not be read: ${e.message}`, true);
    return;
  }

  if (!netAnswer.mayPublish) {
    $("addItemBody").innerHTML = `<p class="hint" id="netSays" role="status" aria-live="polite">Your role does not include
      publishing hosted feature layers, which a network analysis service needs. An administrator can change your role.</p>`;
    return;
  }

  if (netLayers.length === 0) {
    $("addItemBody").innerHTML = `<p class="hint" id="netSays" role="status" aria-live="polite">There is no line layer you can
      read. Publish your streets as a feature layer first — a shapefile, a GeoPackage or a PostGIS table of lines — and come back.</p>`;
    return;
  }

  $("addItemBody").innerHTML = `
    <p class="hint">Routes, service areas and closest facilities over the streets of a line layer. Lines that share an end
      are joined; a street is driven at the speed in its field, or at a speed you give. ArcGIS clients find it as a network
      analysis service.</p>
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
      <input type="text" id="netTitle" maxlength="250" autocomplete="off"></div>
    <p class="hint" id="netSays" role="status" aria-live="polite"></p>
    <div id="netPublished"></div>`;
  netDrawPublished();
  $("netLayer").focus();
}

/** The field choices for the layer picked, guessed from their names; the layer select itself is not redrawn. */
async function netLayerPicked() {
  const id = $("netLayer").value;
  const box = $("netFields");
  $("netPublish").disabled = true;
  box.innerHTML = "";
  if (!id) return;
  netSay("netSays", "Reading the layer's fields…");

  let fields;
  try {
    fields = ((await api(`/content/network-services/layers/${encodeURIComponent(id)}`)) || {}).fields || [];
  } catch (e) {
    netSay("netSays", `The fields could not be read: ${e.message}`, true);
    return;
  }

  const speed = netGuess(fields, true, [/^maxspeed$/i, /speed/i, /^kmh$/i, /^mph$/i, /hiz/i]);
  const minutes = netGuess(fields, true, [/^minutes$/i, /travel_?time/i, /dakika/i, /^time$/i]);
  const oneway = netGuess(fields, false, [/^oneway$/i, /one_?way/i, /tek_?yon/i]);
  const name = netGuess(fields, false, [/^name$/i, /street/i, /^ad$/i, /sokak/i, /cadde/i, /label/i]);
  box.innerHTML = `
    <fieldset class="netfields"><legend>How the streets are driven</legend>
      <div class="stacked"><label for="netSpeed">Speed field</label>
        <select id="netSpeed" aria-describedby="netSpeedHint">${netFieldOptions(fields, true, speed)}</select>
        <span class="hint" id="netSpeedHint">A number per street. Ignored where a travel-time field is chosen and filled.</span></div>
      <div class="stacked"><label for="netUnits">Speed in</label>
        <select id="netUnits"><option value="kmh">km/h</option><option value="mph">mph</option></select></div>
      <div class="stacked"><label for="netMinutes">Travel-time field, in minutes</label>
        <select id="netMinutes">${netFieldOptions(fields, true, minutes)}</select></div>
      <div class="stacked"><label for="netDefault">Speed of a street with neither, km/h</label>
        <input type="number" id="netDefault" min="1" max="200" step="1" inputmode="numeric" aria-describedby="netDefaultHint">
        <span class="hint" id="netDefaultHint">Leave empty to answer by distance only when no street has a time.</span></div>
      <div class="stacked"><label for="netOneway">One-way field</label>
        <select id="netOneway" aria-describedby="netOnewayHint">${netFieldOptions(fields, false, oneway)}</select>
        <span class="hint" id="netOnewayHint">FT or yes: only along the line as drawn. TF or -1: only against it. Anything else: both ways.</span></div>
      <div class="stacked"><label for="netStreet">Street name field</label>
        <select id="netStreet" aria-describedby="netStreetHint">${netFieldOptions(fields, false, name)}</select>
        <span class="hint" id="netStreetHint">Used in directions.</span></div>
    </fieldset>`;
  const layer = netLayers.find(l => l.id === id);
  if (layer && !$("netName").value) $("netName").value = String(layer.service || "").replace(/[^A-Za-z0-9_-]/g, "_").slice(0, 32) + "_network";
  if (layer && !$("netTitle").value) $("netTitle").value = `${layer.title} network`;
  $("netPublish").disabled = false;
  netSay("netSays", `${fields.length} fields read. Check the guesses, then publish.`);
}

/** What a publish answered, as a sentence: the counts, the address, and anything the publisher should fix. */
function netReportSentence(made) {
  const r = made.report || {};
  const loose = r.parts > 1
    ? ` The streets fall into ${r.parts} unconnected parts; the largest has ${r.largestPart} of the ${r.edges}, and a stop in another part cannot reach a stop in it.`
    : "";
  const unknown = r.unknownOneWay ? ` ${r.unknownOneWay} one-way values were not recognised and are driven both ways.` : "";
  const skipped = r.skippedNoShape ? ` ${r.skippedNoShape} rows had no line and were left out.` : "";
  const time = r.hasTime ? "" : " No street has a speed or a time, so it answers by distance only.";
  return `Published: ${r.edges} streets, ${r.junctions} junctions, built in ${r.milliseconds} ms. Clients reach it at ${made.url}.${loose}${unknown}${skipped}${time}`;
}

async function netPublish(button) {
  const name = $("netName").value.trim();
  if (!/^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$/.test(name)) {
    $("netName").setAttribute("aria-invalid", "true");
    netSay("netSays", "Give the service a name of letters, digits, _ and -, starting with a letter or digit.", true);
    $("netName").focus();
    return;
  }
  $("netName").removeAttribute("aria-invalid");
  const fallback = $("netDefault").value.trim();
  const mapping = {
    speedField: $("netSpeed").value || null,
    speedUnits: $("netUnits").value,
    minutesField: $("netMinutes").value || null,
    oneWayField: $("netOneway").value || null,
    nameField: $("netStreet").value || null,
    defaultSpeedKmh: fallback ? Number(fallback) : null,
  };
  button.disabled = true;
  netSay("netSays", "Building the network…");
  try {
    const made = await api("/content/network-services", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name, title: $("netTitle").value.trim() || name, layer: $("netLayer").value, mapping }),
    });
    netSay("netSays", netReportSentence(made));
    netAnswer = (await api("/content/network-services").catch(() => null)) || netAnswer;
    netDrawPublished();
  } catch (e) {
    netSay("netSays", `It was not published: ${e.message}`, true);
  } finally {
    button.disabled = false;
  }
}

/** The services already published, with Rebuild and Delete where the caller may change them. */
function netDrawPublished() {
  const box = $("netPublished");
  if (!box) return;
  const kept = document.activeElement && box.contains(document.activeElement) ? document.activeElement.dataset.netKey : null;
  const services = netAnswer.services || [];
  box.innerHTML = services.length === 0 ? "" : `
    <h4 id="netPublishedTitle" tabindex="-1">Published network services</h4>
    <ul class="netlist">${services.map(s => `
      <li>
        <span class="netname"><b>${h(s.title)}</b> <span class="val">${[s.title !== s.name ? s.name : "", s.layer ? s.layer.title : ""].filter(Boolean).map(h).join(" · ")}</span></span>
        <span class="netrow">
          <a href="${h(s.url)}" target="_blank" rel="noopener">REST</a>
          ${s.mayChange ? `<button type="button" class="tiny" data-net-rebuild="${h(s.name)}" data-net-key="r:${h(s.name)}">Rebuild</button>
          <button type="button" class="tiny danger" data-net-delete="${h(s.name)}" data-net-key="d:${h(s.name)}">Delete</button>` : ""}
        </span>
      </li>`).join("")}</ul>`;
  // Focus stays where it was across the redraw; a deleted row's button gives it to the heading.
  if (kept) {
    const again = box.querySelector(`[data-net-key="${CSS.escape(kept)}"]`);
    (again || $("netPublishedTitle") || $("netLayer")).focus();
  }
}

async function netRebuild(name) {
  netSay("netSays", `Rebuilding ${name}…`);
  try {
    const r = (await api(`/content/network-services/${encodeURIComponent(name)}/rebuild`, { method: "POST" })).report || {};
    netSay("netSays", `${name} rebuilt from its layer: ${r.edges} streets, ${r.junctions} junctions.`);
  } catch (e) {
    netSay("netSays", `${name} was not rebuilt: ${e.message}`, true);
  }
}

async function netDelete(name) {
  if (!confirm(`Delete the network service ${name}? Its line layer is kept. It goes to the recycle bin.`)) return;
  try {
    await api(`/content/network-services/${encodeURIComponent(name)}`, { method: "DELETE" });
    netAnswer = (await api("/content/network-services").catch(() => null)) || netAnswer;
    netDrawPublished();
    netSay("netSays", `${name} was deleted. The recycle bin keeps it.`);
  } catch (e) {
    netSay("netSays", `${name} was not deleted: ${e.message}`, true);
  }
}

// ------------------------------------------------------------------ Server › Utilities › Routing service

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
      Clients see it only if they may read it, so share it with the organization. ArcGIS Enterprise has this under
      Organization › Settings › Utility services › Directions and Routing.</p>
    <label for="netChosen" style="display:block">Network service:</label>
    <select id="netChosen" style="width:100%" aria-describedby="netChoiceSays"${netAnswer.mayChoose ? "" : " disabled"}>
      <option value="">None</option>
      ${netChoiceOptions(services, netAnswer.routing, chosen)}
    </select>
    <div class="row"><button class="primary" id="netChoiceSave"${netAnswer.mayChoose ? "" : " disabled"}>Save routing service</button></div>
    <p class="hint" id="netChoiceSays" role="status" aria-live="polite">${services.length === 0 && !netAnswer.routing
      ? "No network analysis service is published yet: Content › New item › Network analysis service makes one."
      : chosen ? `Clients use ${h(chosen)}.` : "Clients are offered no routing service."}</p>`;
}

/** The choices after None: the network services, then the operator's Valhalla when one is configured (ADR-323). */
function netChoiceOptions(services, routing, chosen) {
  const options = services.map(s => ({ value: s.name, label: `${s.title} (${s.name}, ${s.sharing})` }));
  if (routing) options.push({ value: routing.name, label: `${routing.title} — ${routing.name}, ${routing.sharing}` });
  return options.map(o => `<option value="${h(o.value)}"${o.value === chosen ? " selected" : ""}>${h(o.label)}</option>`).join("");
}

async function netSaveChoice(button) {
  const name = $("netChosen").value || null;
  button.disabled = true;
  try {
    const r = await api("/admin/settings/network-service", {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    });
    netAnswer.chosen = r.name;
    const picked = (netAnswer.services || []).find(s => s.name === r.name);
    const unshared = picked && picked.sharing === "private" ? " It is private, so only you will see it; share it with the organization for everyone." : "";
    netSay("netChoiceSays", `Saved. ${r.note}${unshared}`);
  } catch (e) {
    netSay("netChoiceSays", `Not saved: ${e.message}`, true);
    $("netChosen").focus();
  } finally {
    button.disabled = false;
  }
}

if (typeof document !== "undefined") document.addEventListener("click", event => {
  const t = event.target instanceof Element
    ? event.target.closest("#kindNetwork, #netBack, #netCancel, #netPublish, #netChoiceSave, [data-net-rebuild], [data-net-delete]")
    : null;
  if (!t) return;
  if (t.id === "kindNetwork") netDraw();
  else if (t.id === "netBack") {
    // The New item dialog's first screen, which console.js draws.
    if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } // eslint-disable-line no-undef
  } else if (t.id === "netCancel") $("addItem").close();
  else if (t.id === "netPublish") netPublish(t);
  else if (t.id === "netChoiceSave") netSaveChoice(t);
  else if (t.dataset.netRebuild) netRebuild(t.dataset.netRebuild);
  else if (t.dataset.netDelete) netDelete(t.dataset.netDelete);
});

if (typeof document !== "undefined") document.addEventListener("change", event => {
  if (event.target instanceof Element && event.target.id === "netLayer") netLayerPicked();
});

if (typeof document !== "undefined") document.addEventListener("input", event => {
  if (event.target instanceof Element && event.target.id === "netName") event.target.removeAttribute("aria-invalid");
});

// For tests under node: the pure helpers, without a document.
if (typeof module !== "undefined" && module.exports) module.exports = { netGuess, netFieldOptions, netReportSentence, netChoiceOptions };
