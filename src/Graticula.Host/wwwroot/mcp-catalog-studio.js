/* ---- MCP catalogs — ADR-344 §5.3 ------------------------------------------------------------------------------------
 * Two places.
 *
 *   New item › MCP catalog: Catalog details (a name of at most 50 characters and a description of at most 1,024, as
 *   ArcGIS Enterprise's) and Catalog components (the tools it offers, chosen from those this member is offered at /mcp
 *   now); added through the portal's own addItem as an item of type "MCP Catalog" whose content is { "tools": [names] },
 *   the description as its summary. Its address for AI clients is /mcp/{id}, shown with a Copy button when it is made.
 *   The tools every catalog offers whatever it names (ADR-344 §5.8 (o)) are shown ticked and cannot be cleared; the
 *   server says which they are.
 *
 *   Content › the item page: the catalog's URL and its components, and Edit for whoever manages it, which reopens the
 *   same form on the New item dialog and saves through the portal's updateItem.
 *
 * A classic script: it shares console.js's global namespace, so every name here starts with `mc`, and it uses
 * console.js's `$`, `h`, `api` and `signedInAs`, which exist by the time either is drawn.
 */

/** What GET /content/mcp/tools last answered. */
let mcAnswer = { enabled: false, edit: false, admin: false, endpoint: "", always: [], withTasks: [], tools: [] };

/** The catalog being edited — { id, owner, title, tools } — or null when one is being made. */
let mcEditing = null;

/** True while a create or a save is in flight. */
let mcBusy = false;

const MC_TIERS = [
  ["read", "Read", "Look things up: services, layers, features, maps, places, routes and task descriptions."],
  ["edit", "Edit", "Change features and attachments, make forms, web maps and dashboards, and run geoprocessing tasks and toolboxes."],
  ["admin", "Administration", "Publish, share and delete items, and manage members and groups."],
];

/** Says something in the form's status line, which is aria-live; emptied first so the same sentence is read twice. */
function mcSay(text, bad = false) {
  const line = $("mcatSays");
  if (!line) return;
  line.textContent = "";
  line.classList.toggle("bad-inline", bad);
  if (text) setTimeout(() => { line.textContent = text; }, 30);
}

/** A tool's description, to its first sentence: the list is for choosing, the model reads the whole one. */
function mcFirstSentence(text) {
  const t = String(text || "").trim();
  const end = t.search(/(?<!\be\.g|\bi\.e)\.(\s|$)/);
  return end > 0 ? t.slice(0, end + 1) : t;
}

/** Whether a tool name is a toolbox's own, `{toolbox}__{tool}`, or the task runner: either brings the task tools. */
function mcIsTask(name) {
  return name === "run_gp_task" || String(name).includes("__");
}

/**
 * Why a tool is in every catalog, or "" when it is not: always, or because a task is chosen. `chosen` is the names ticked
 * by hand (ADR-344 §5.8 (o)).
 */
function mcIncluded(name, chosen) {
  if ((mcAnswer.always || []).includes(name)) return "always";
  if ((mcAnswer.withTasks || []).includes(name) && [...chosen].some(mcIsTask)) return "task";
  return "";
}

/** The address an AI client is given for a catalog. */
function mcAddress(id) {
  const base = mcAnswer.endpoint || `${location.origin}/mcp`;
  return `${base}/${String(id).replace(/-/g, "")}`;
}

/** The checkboxes of one tier; `chosen` is the set already in the catalog. */
function mcTierFieldset([tier, label, about], chosen) {
  const tools = mcAnswer.tools.filter(t => t.tier === tier);
  if (tools.length === 0) return "";
  // A group rather than a fieldset: a legend cannot share its line with a button without one covering the
  // description, and the heading names the group exactly as the legend did (design review, round 3).
  return `<div role="group" class="mctier" aria-labelledby="mcatTierName_${tier}" aria-describedby="mcatTierAbout_${tier}">
      <div class="mctierhead">
        <span class="mctiername" id="mcatTierName_${tier}">${h(label)} <span class="hint">(${tools.length})</span></span>
        <button type="button" class="tiny ghost mcatall" data-mcat-all="${tier}" data-mcat-label="${h(label.toLowerCase())}"></button>
      </div>
      <p class="hint" id="mcatTierAbout_${tier}">${h(about)}</p>
      ${tools.map(t => `<div class="mctool">
        <input type="checkbox" id="mcatTool_${h(t.name)}" value="${h(t.name)}" data-mc-tool${chosen.has(t.name) ? " checked" : ""}
          aria-describedby="mcatToolAbout_${h(t.name)}">
        <label for="mcatTool_${h(t.name)}">${h(t.title)} <code>${h(t.name)}</code>
          <span class="tag mctag" id="mcatToolWhy_${h(t.name)}" hidden></span></label>
        <p class="hint" id="mcatToolAbout_${h(t.name)}">${h(mcFirstSentence(t.description))}</p>
      </div>`).join("")}
    </div>`;
}

/** Draws the form on the New item dialog: a new catalog, or `mcEditing`'s tools. */
async function mcDraw() {
  $("addItemTitle").textContent = mcEditing ? `Edit MCP catalog — ${mcEditing.title}` : "New MCP catalog";
  $("addItemBody").innerHTML = `<div id="mcatMain"><p class="hint">Reading the tools AI clients are offered&hellip;</p></div>`;
  // The status sits beside the button that caused it, not below a list two screens long (design review).
  $("addItemFoot").innerHTML = `
    ${mcEditing ? "" : `<button type="button" class="ghost" id="mcatBack">Back</button>`}
    <p id="mcatSays" class="mcsays fill" role="status" aria-live="polite" tabindex="-1"></p>
    <span id="mcatCount" class="hint mccount"></span>
    <button type="button" class="ghost" id="mcatCancel">Cancel</button>
    <button type="button" class="primary" id="mcatSave">${mcEditing ? "Save" : "Create MCP catalog"}</button>`;
  $("addItemTitle").focus({ preventScroll: true });

  try {
    mcAnswer = await api("/content/mcp/tools") || mcAnswer;
  } catch (e) {
    $("mcatMain").innerHTML = "";
    mcSay(`The tools could not be read: ${e.message}`, true);
    return;
  }

  if (!mcAnswer.enabled) {
    $("mcatMain").innerHTML = `<p class="hint">AI clients are turned off in this organization, so there are no tools to choose.
      An administrator turns them on in <a href="#/orgai">Organization › Settings › AI assistants › AI clients</a>.</p>`;
    $("mcatSave").hidden = true;
    return;
  }

  const chosen = new Set(mcEditing ? mcEditing.tools : []);
  const missing = mcEditing ? mcEditing.tools.filter(n => !mcAnswer.tools.some(t => t.name === n)) : [];
  $("mcatMain").innerHTML = `
    <p class="hint">A catalog offers AI clients only the tools you choose, at an address of its own — for one task or one
      team. Each tool still runs as the person who connected, with their permissions; sharing the catalog shares the
      address, not data.</p>
    <h4 id="mcatDetailsHead">Catalog details</h4>
      <div class="stacked"><label for="mcatTitle">Name</label>
        <input type="text" id="mcatTitle" maxlength="50" autocomplete="off" aria-describedby="mcatTitleHint"
          value="${h(mcEditing ? mcEditing.title : "")}">
        <p class="hint" id="mcatTitleHint">At most 50 characters.</p></div>
      <div class="stacked"><label for="mcatDescription">Description <span class="hint">(optional)</span></label>
        <textarea id="mcatDescription" rows="3" maxlength="1024" aria-describedby="mcatDescriptionHint">${h(mcEditing ? mcEditing.snippet || "" : "")}</textarea>
        <p class="hint" id="mcatDescriptionHint">What the catalog is for, so whoever it is shared with knows. At most 1,024 characters.</p></div>
    <h4 id="mcatComponentsHead">Catalog components</h4>
    ${mcAlwaysLine(true)}
    ${MC_TIERS.map(t => mcTierFieldset(t, chosen)).join("")}
    ${missing.length ? `<p class="hint" id="mcatMissing">Also in this catalog, and not offered to you now: ${missing.map(n => `<code>${h(n)}</code>`).join(", ")}.
      They are kept when you save.</p>` : ""}
    ${!mcAnswer.edit ? `<p class="hint">Edit tools are not listed because this organization offers AI clients reading only.</p>` : ""}`;
  mcCount();
  ($("mcatTitle") || $("addItemBody").querySelector("[data-mc-tool]"))?.focus({ preventScroll: true });
}

/** The sentence that says which tools every catalog has, by their titles; on the form it asks for the rest. */
function mcAlwaysLine(forForm = false) {
  const title = n => mcAnswer.tools.find(t => t.name === n)?.title || n;
  const always = (mcAnswer.always || []).filter(n => mcAnswer.tools.some(t => t.name === n));
  if (always.length === 0) return "";
  const tasks = (mcAnswer.withTasks || []).filter(n => mcAnswer.tools.some(t => t.name === n));
  return `<p class="hint" id="mcatAlways">Every catalog includes ${always.map(n => h(title(n))).join(", ")}${tasks.length
    ? `, and ${tasks.map(n => h(title(n))).join(" and ")} once it has a geoprocessing task` : ""}.${forForm ? " Choose the rest." : ""}</p>`;
}

/**
 * Ticks and locks the tools every catalog includes, and says why beside each; then the button and the tiers' buttons.
 * A locked box is aria-disabled rather than disabled, so it is still reached and its reason read (design review).
 */
function mcCount() {
  const body = $("addItemBody");
  const button = $("mcatSave");
  if (!button || !body) return;
  const hand = new Set([...body.querySelectorAll("[data-mc-tool]:checked:not([data-mc-locked])")].map(i => i.value));
  body.querySelectorAll("[data-mc-tool]").forEach(box => {
    const why = mcIncluded(box.value, hand);
    const was = box.hasAttribute("data-mc-locked");
    if (why) {
      if (!was) box.dataset.mcHand = box.checked ? "1" : "";
      box.checked = true;
      box.setAttribute("data-mc-locked", why);
      box.setAttribute("aria-disabled", "true");
    } else if (was) {
      box.checked = box.dataset.mcHand === "1";
      box.removeAttribute("data-mc-locked");
      box.removeAttribute("aria-disabled");
    }
    const tag = $(`mcatToolWhy_${box.value}`);
    if (tag) {
      tag.textContent = why === "always" ? "Always included" : why === "task" ? "With a task" : "";
      tag.hidden = !why;
      // The tag is in the label, so the name says it once; it is not a description as well (design review, round 2).
    }
  });
  const n = mcChosen().length;
  const included = body.querySelectorAll("[data-mc-tool][data-mc-locked]").length;
  button.textContent = mcEditing ? "Save" : "Create MCP catalog";
  // The count is said beside the button, so it is seen without scrolling back up; it counts what is ticked on screen,
  // both kinds, so it never contradicts the boxes (design review, round 2).
  const count = $("mcatCount");
  if (count) count.textContent = `${included ? `${included} included · ` : ""}${n} chosen`;
  // "Choose at least one tool" is wrong the moment one is ticked (design review).
  if (n > 0 && $("mcatSays")?.classList.contains("bad-inline")) mcSay("");
  // Each tier's button says what it will do now, and its name says it too (WCAG 2.5.3, design review).
  body.querySelectorAll("[data-mcat-all]").forEach(all => {
    const boxes = [...all.closest(".mctier").querySelectorAll("[data-mc-tool]:not([data-mc-locked])")];
    all.hidden = boxes.length === 0;
    const every = boxes.every(b => b.checked);
    all.textContent = every ? "Clear" : "Select all";
    all.setAttribute("aria-label", `${every ? "Clear" : "Select all"} ${all.dataset.mcatLabel} tools`);
  });
}

/**
 * The tool names chosen by hand, in the order they are listed, with those kept that this member is not offered now. The
 * tools every catalog includes are not stored: the server adds them (ADR-344 §5.8 (o)).
 */
function mcChosen() {
  const ticked = [...$("addItemBody").querySelectorAll("[data-mc-tool]:checked:not([data-mc-locked])")].map(i => i.value);
  const kept = mcEditing ? mcEditing.tools.filter(n => !mcAnswer.tools.some(t => t.name === n)) : [];
  return [...ticked, ...kept];
}

async function mcatSave(button) {
  if (mcBusy) return;
  const tools = mcChosen();
  const title = ($("mcatTitle")?.value || "").trim();
  const description = ($("mcatDescription")?.value || "").trim();
  if (!title) {
    mcSay("Give the catalog a name.", true);
    $("mcatTitle").setAttribute("aria-invalid", "true");
    $("mcatTitle").focus();
    return;
  }
  if (tools.length === 0) {
    const included = $("addItemBody").querySelectorAll("[data-mc-tool][data-mc-locked]").length;
    mcSay(included ? `Choose at least one tool besides the ${included} every catalog includes.` : "Choose at least one tool.", true);
    $("addItemBody").querySelector("[data-mc-tool]:not([data-mc-locked])")?.focus();
    return;
  }

  mcBusy = true;
  button.setAttribute("aria-disabled", "true");
  mcSay(mcEditing ? "Saving…" : "Creating…");
  try {
    const text = JSON.stringify({ tools });
    if (mcEditing) {
      const owner = mcEditing.owner || signedInAs;
      const answer = await api(`/sharing/rest/content/users/${encodeURIComponent(owner)}/items/${encodeURIComponent(mcEditing.id)}/update`, {
        method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" },
        body: new URLSearchParams({ f: "json", text, title, snippet: description }),
      });
      if (!answer || answer.error) throw new Error((answer && answer.error && answer.error.message) || "the server did not say");
      const id = mcEditing.id;
      mcEditing = null;
      $("addItem").close();
      if (typeof toast === "function") toast("Saved.", true); // eslint-disable-line no-undef
      globalThis.GraticulaMcpStudio.mcRefreshItem(id);
      return;
    }
    const answer = await api(`/sharing/rest/content/users/${encodeURIComponent(signedInAs)}/addItem`, {
      method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" },
      body: new URLSearchParams({ f: "json", type: "MCP Catalog", title, typeKeywords: "MCP,Tools", text,
        ...(description ? { snippet: description } : {}) }),
    });
    if (!answer || answer.error || !answer.id) throw new Error((answer && answer.error && answer.error.message) || "the server did not say");
    mcDrawMade(answer.id, title, tools.length);
  } catch (e) {
    mcSay(`${mcEditing ? "Not saved" : "The catalog was not created"}: ${String(e.message).replace(/\.+$/, "")}.`, true);
    button.focus();
  } finally {
    mcBusy = false;
    button.removeAttribute("aria-disabled");
  }
}

/** The screen after a catalog is made: its address, to copy into an AI client, and its page. */
function mcDrawMade(id, title, count) {
  const address = mcAddress(id);
  $("addItemTitle").textContent = "MCP catalog created";
  $("addItemBody").innerHTML = `
    <p><b translate="no">${h(title)}</b> has ${count === 1 ? "one tool" : `${count} tools`} you chose, and those every catalog includes.
      It is private to you until you share it.</p>
    <h4 id="mcatMadeHead">URL</h4>
    <p class="mcaddress"><code id="mcatMadeAddress">${h(address)}</code>
      <button type="button" data-copy="${h(address)}" data-copied="The catalog's address is on the clipboard."
        aria-describedby="mcatMadeHead">Copy</button></p>
    <p class="hint">Paste it into your AI assistant where it asks for a remote MCP server address.</p>`;
  $("addItemFoot").innerHTML = `<span class="fill"></span>
    <a class="btn primary" id="mcatOpenItem" href="#/item/${encodeURIComponent(id)}">Open its page</a>`;
  $("addItemTitle").focus({ preventScroll: true });
}

/** How many tools a catalog of these names offers besides them, because every catalog includes them (§5.8 (o)). */
function mcAlwaysCount(names) {
  const chosen = new Set(names);
  const offered = n => mcAnswer.tools.some(t => t.name === n);
  return [...(mcAnswer.always || []), ...(mcAnswer.withTasks || [])]
    .filter(n => offered(n) && !chosen.has(n) && mcIncluded(n, chosen)).length;
}

/** The item page's part: the URL and the components, and Edit for whoever manages it. */
async function mcItem(doc, box) {
  if (!box) return;
  if (!doc || doc.kind !== "mcpcatalog") { box.hidden = true; box.innerHTML = ""; return; }
  box.hidden = false;
  box.innerHTML = `<h3 id="mcatItemHead">Details</h3><p class="hint">Reading the catalog&hellip;</p>`;
  let tools = [];
  try {
    const [data, offered] = await Promise.all([
      api(`/sharing/rest/content/items/${encodeURIComponent(doc.id)}/data?f=json`),
      api("/content/mcp/tools").catch(() => null),
    ]);
    tools = Array.isArray(data && data.tools) ? data.tools.filter(n => typeof n === "string") : [];
    if (offered) mcAnswer = offered;
  } catch (e) {
    box.innerHTML = `<h3 id="mcatItemHead">Details</h3><p class="bad-inline">The catalog could not be read: ${h(e.message)}</p>`;
    return;
  }
  const address = mcAddress(doc.id);
  box.dataset.mcTools = JSON.stringify(tools);
  box.innerHTML = `
    <h3 id="mcatItemHead">Details</h3>
    <h4 id="mcatItemAddressHead">URL</h4>
    <p class="mcaddress"><code id="mcatItemAddress">${h(address)}</code>
      <button type="button" data-copy="${h(address)}" data-copied="The catalog's address is on the clipboard."
        aria-describedby="mcatItemAddressHead">Copy</button></p>
    <p class="hint">Whoever this item is shared with can connect to it. Each tool runs as the person who connected,
      with their permissions.</p>
    <div class="mcitemhead"><h3 id="mcatItemToolsHead">Catalog components <span class="hint">(${tools.length}${mcAlwaysCount(tools)
      ? `, plus ${mcAlwaysCount(tools)} always included` : ""})</span></h3>
    ${doc.manages ? `<button type="button" id="mcatItemEdit" data-mc-id="${h(doc.id)}" data-mc-owner="${h(doc.owner || "")}"
      data-mcat-title="${h(doc.title || "")}" data-mc-snippet="${h(doc.snippet || "")}" aria-describedby="mcatItemToolsHead">Edit</button>` : ""}</div>
    ${tools.length ? `<ul class="mcitemtools${tools.length > 5 ? " many" : ""}" aria-labelledby="mcatItemToolsHead">${tools.map(n => {
      const known = mcAnswer.tools.find(t => t.name === n);
      return `<li>${known ? `${h(known.title)} ` : ""}<code>${h(n)}</code></li>`;
    }).join("")}</ul>`
      : `<p class="hint">None chosen yet.</p>`}
    ${mcAlwaysLine()}`;
}

/** Draws the item page's part again after a save, if that page is the one showing. */
function mcRefreshItem(id) {
  const box = $("docMcp");
  if (!box || box.hidden) return;
  const land = tries => {
    const edit = $("mcatItemEdit");
    if (edit) edit.focus();
    else if (tries < 40) setTimeout(() => land(tries + 1), 50);
  };
  const again = typeof showDocumentItem === "function" // eslint-disable-line no-undef -- console.js's
    ? showDocumentItem(id) // eslint-disable-line no-undef
    : mcItem({ id, kind: "mcpcatalog", manages: true, owner: $("mcatItemEdit")?.dataset.mcOwner, title: $("mcatItemEdit")?.dataset.mcatTitle }, box);
  Promise.resolve(again).then(() => land(0));
}

globalThis.GraticulaMcpStudio = { mcItem, mcRefreshItem, mcFirstSentence, mcIncluded };

if (typeof document !== "undefined") document.addEventListener("click", event => {
  const t = event.target instanceof Element ? event.target.closest("#kindMcpCatalog, #mcatBack, #mcatCancel, #mcatSave, #mcatItemEdit, #mcatOpenItem") : null;
  if (!t) return;
  if (t.id === "kindMcpCatalog") { mcEditing = null; mcDraw(); }
  else if (t.id === "mcatBack") { if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } } // eslint-disable-line no-undef
  else if (t.id === "mcatCancel") { mcEditing = null; $("addItem").close(); }
  else if (t.id === "mcatSave") mcatSave(t);
  else if (t.id === "mcatOpenItem") {
    $("addItem").close();
    // The item page draws after the route changes; its heading takes focus, so the move is announced (design review).
    let tries = 0;
    const land = () => {
      const head = $("docTitle");
      if (head && head.offsetParent !== null && head.textContent.trim()) head.focus();
      else if (++tries < 40) setTimeout(land, 50);
    };
    setTimeout(land, 50);
  }
  else if (t.id === "mcatItemEdit") {
    let tools = [];
    try { tools = JSON.parse($("docMcp")?.dataset.mcTools || "[]"); } catch { tools = []; }
    mcEditing = { id: t.dataset.mcId, owner: t.dataset.mcOwner, title: t.dataset.mcatTitle, snippet: t.dataset.mcSnippet, tools };
    addItemOpener = t; // eslint-disable-line no-undef -- console.js's: the dialog gives focus back to Edit tools on close
    $("addItem").showModal();
    mcDraw();
  }
});

if (typeof document !== "undefined") document.addEventListener("input", event => {
  if (event.target instanceof Element && event.target.id === "mcatTitle") event.target.removeAttribute("aria-invalid");
});

if (typeof document !== "undefined") document.addEventListener("change", event => {
  if (!(event.target instanceof Element) || !event.target.hasAttribute("data-mc-tool")) return;
  if (event.target.hasAttribute("data-mc-locked")) {
    event.target.checked = true;
    mcSay(event.target.dataset.mcLocked === "always" ? "Every catalog includes this tool." : "Included while the catalog has a geoprocessing task.");
  }
  mcCount();
});

if (typeof document !== "undefined") document.addEventListener("click", event => {
  const all = event.target instanceof Element ? event.target.closest("[data-mcat-all]") : null;
  if (!all) return;
  const boxes = [...all.closest(".mctier").querySelectorAll("[data-mc-tool]:not([data-mc-locked])")];
  const every = boxes.every(b => b.checked);
  boxes.forEach(b => { b.checked = !every; });
  mcCount();
});

if (typeof module !== "undefined" && module.exports) {
  module.exports = { mcFirstSentence, mcIncluded, mcIsTask, mcAlwaysCount, setAnswer: a => { mcAnswer = a; } };
}
