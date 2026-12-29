/* ---- A group's content in one file — ADR-383 §5.6 -------------------------------------------------------------------
 * The Content tab of a group offers Export content and Import content to its owner and to an administrator. Export lists
 * what a package can carry and why the rest is left out; import reads a package that is in Content or on this device, says
 * what is already here, and puts the items into the group. Both are jobs of the server: closing the dialog does not stop
 * one, and its end is said wherever the member then is.
 *
 * A classic script: it shares console.js's global namespace, so every name here starts with `gpk`, and it uses console.js's
 * `$`, `h`, `num`, `api`, `toast`, `fileSize`, `itemTypeName`, `sendDocument`, `downloadDocument` and `refreshGroup`.
 */

/** What the dialog is about: the group, the way, what was read, and the choices. */
let gpkState = null;

/**
 * The jobs of this tab, by group: one going on, or one that ended while its dialog was closed, whose result the next
 * opening shows. Kept in the tab's own storage, so a page loaded again goes on asking and can still say how it ended.
 */
const gpkGoing = new Map();
const gpkKeep = () => {
  try { sessionStorage.setItem("gis-group-packages", JSON.stringify([...gpkGoing.values()])); } catch { /* private mode: this page only */ }
};

/** The start of what is shown: on a short screen the dialog scrolls as one, and a new state began under its head. */
const gpkTop = () => { $("gpkDialog").scrollTop = 0; $("gpkBody").scrollTop = 0; };

/** A field that was refused, said to be so and by what; undone when it is written in. */
const gpkRefuse = (field, message) => {
  gpkSay(message, true);
  field.setAttribute("aria-invalid", "true");
  field.setAttribute("aria-describedby", "gpkSays");
  field.focus();
};

const gpkRest = async (path, form) => {
  const answer = await api(`/sharing/rest/${path}`, form
    ? { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: new URLSearchParams({ f: "json", ...form }) }
    : undefined);
  if (answer?.error) throw new Error(answer.error.message || "The server refused it.");
  return answer;
};

const gpkSay = (message, bad = false) => {
  const says = $("gpkSays");
  if (!says) return;
  says.classList.toggle("bad-inline", bad);
  says.classList.toggle("hint", !bad);
  says.textContent = message;
};

const gpkBusy = (button, busy) => { if (busy) button.setAttribute("aria-disabled", "true"); else button.removeAttribute("aria-disabled"); };

const gpkIsBusy = button => !button || button.getAttribute("aria-disabled") === "true";

/** The owner's and an administrator's buttons on the Content tab. */
function gpkTools(one) {
  const may = !!one.mayDelete && !!one.id;
  $("groupExport").hidden = !may || !(one.items || []).length;
  $("groupImport").hidden = !may;
}

function gpkOpen(way) {
  const one = groupNow;
  if (!one) return;
  const back = document.activeElement;
  gpkState = { way, id: one.id, title: one.title || one.name, back, offers: [], left: [], picked: new Set(), pack: null, preview: null, uploads: new Set(), chosen: null };
  $("gpkTitle").textContent = way === "export" ? "Export content" : "Import content";
  $("gpkDialog").showModal();
  $("gpkTitle").focus();
  const going = gpkGoing.get(one.id);
  if (going) {
    gpkState.way = going.way;
    gpkState.job = going;
    $("gpkTitle").textContent = going.way === "export" ? "Export content" : "Import content";
    if (going.now) gpkDrawDone(going, going.now); else gpkDrawGoing(going, way);
    return;
  }
  if (way === "export") gpkLoadExport(); else gpkLoadImport();
}

const gpkFoot = go => {
  $("gpkFoot").innerHTML = `<p class="hint fill" id="gpkSays" role="status" aria-live="polite"></p>
    <button type="button" class="ghost" id="gpkCancel">Cancel</button>
    ${go}`;
};

/** The caller's folders; with the name of one to choose, which is made when it is not there. */
const gpkFolders = (fallback = "") => {
  const has = !fallback || myFolders.some(f => f.title.toLowerCase() === fallback.toLowerCase());
  return `<option value="">No folder</option>${has ? "" : `<option value="new" selected translate="no">${h(fallback)}</option>`}${
    myFolders.map(f => `<option value="${h(f.id)}" translate="no"${f.title.toLowerCase() === fallback.toLowerCase() ? " selected" : ""}>${h(f.title)}</option>`).join("")}`;
};

const gpkFolderAsked = (byId, byName) => {
  const said = $("gpkFolder").value;
  return said === "new" ? { [byName]: "Exports" } : { [byId]: said || "/" };
};

async function gpkFoldersRead() {
  myFolders = (await api("/content/folders").catch(() => null))?.folders || myFolders;
}

/* ------------------------------------------------------------------------------------------------------------- export */

async function gpkLoadExport() {
  const s = gpkState;
  $("gpkBody").innerHTML = `<p class="hint">Reading the group's items…</p>`;
  gpkFoot(`<button type="button" class="primary" id="gpkGo" aria-disabled="true">Export</button>`);
  try {
    const [offers] = await Promise.all([gpkRest(`community/groups/${s.id}/export`, { previewOnly: "true" }), gpkFoldersRead()]);
    if (s !== gpkState) return;
    s.offers = offers.results || [];
    s.left = offers.itemsSkipped || [];
    s.picked = new Set(s.offers.map(o => o.id));
  } catch (e) {
    if (s !== gpkState) return;
    $("gpkBody").innerHTML = `<p class="bad-inline" role="alert">${h(e.message || String(e))}</p>`;
    $("gpkFoot").innerHTML = `<button type="button" class="ghost" id="gpkCancel">Close</button>
      <button type="button" class="primary" id="gpkAgain">Try again</button>`;
    return;
  }

  if (!s.offers.length) {
    $("gpkBody").innerHTML = `<p>Nothing in this group can be put into a package.</p>${gpkLeft(s.left, true)}`;
    $("gpkFoot").innerHTML = `<button type="button" class="primary" id="gpkCancel">Close</button>`;
    return;
  }

  const stem = s.title.replace(/[^\p{L}\p{N}]+/gu, "_").replace(/^_+|_+$/g, "").slice(0, 100) || "group";
  $("gpkBody").innerHTML = `
    <p class="hint">Puts copies of the items into one file, an export package (.epk). Import it into a group of another Graticula
      server, or keep it as a copy. The items here do not change.</p>
    <fieldset class="offered gpklist"><legend>Items to export</legend>
      <label class="check gpkall"><input type="checkbox" id="gpkAll" checked> <span>All items</span></label>
      <div class="gpkrows" id="gpkRows">${s.offers.map(o => gpkRow(o)).join("")}</div>
    </fieldset>
    ${gpkLeft(s.left, false)}
    <div class="stacked"><label for="gpkName">Package name</label>
      <input type="text" id="gpkName" maxlength="180" autocomplete="off" spellcheck="false" value="${h(`${stem}_${new Date().toISOString().slice(0, 10)}`)}"></div>
    <div class="stacked"><label for="gpkFolder">Folder of your content</label>
      <select id="gpkFolder">${gpkFolders("Exports")}</select></div>`;
  gpkBusy($("gpkGo"), false);
  gpkCount();
}

/** An item's kind in Studio's words: a package and a preview name it by its ArcGIS type. */
const gpkKind = type => ({
  "Feature Service": "Feature layer", "Vector Tile Service": "Vector tile layer", "Image Service": "Imagery layer", "Map Service": "Map image layer",
  "Web Map": "Web map", "Web Scene": "Web scene", "CSV": "CSV table", "Image": "Picture", "Microsoft Word": "Word document",
  "Microsoft Excel": "Excel workbook", "Microsoft Powerpoint": "PowerPoint presentation", "Document Link": "Document link",
  "Web Experience": "Experience", "StoryMap": "Story", "Web Mapping Application": "Web app",
  "GeoJson": "GeoJSON", "File Geodatabase": "File geodatabase",
})[type] || itemTypeName(type);

/** An item with its box: its name, its kind, its size where one is known, and whether it is here. */
const gpkRow = (o, here = false) => `<label class="check"><input type="checkbox" data-gpk="${h(o.id)}"${gpkState.picked.has(o.id) ? " checked" : ""}>
  <span><span dir="auto" translate="no">${h(o.title || o.id)}</span><span class="hint"><bdi>${h(gpkKind(o.type))}</bdi>${
    o.size > 0 ? ` · <bdi>${fileSize(o.size)}</bdi>` : ""}${here && o.exists ? ` · <span class="gpkhere">Already here</span>` : ""}</span></span></label>`;

/** What is left out, and why — open where nothing else is shown. */
function gpkLeft(lines, open) {
  if (!lines.length) return "";
  return `<details class="gpkleft"${open ? " open" : ""}><summary>${lines.length === 1 ? "1 item cannot be exported" : `${num(lines.length)} items cannot be exported`}</summary>
    ${gpkLines(lines)}</details>`;
}

/** Items with what is said of each. A sentence to an element, so each is translated whole. */
const gpkLines = lines => `<ul class="gpklines">${lines.map(l => `<li><b dir="auto" translate="no">${h(l.title || l.itemId)}</b>${
  [l.reason, ...(l.notes || [])].filter(Boolean).map(t => `<span>${h(t)}</span>`).join("")}</li>`).join("")}</ul>`;

/** How many are ticked, in the button's sentence and on the box above them. */
function gpkCount() {
  const s = gpkState, of = s.way === "export" ? s.offers.length : s.preview.results.length, n = s.picked.size;
  const all = $("gpkAll");
  if (all) { all.checked = n === of; all.indeterminate = n > 0 && n < of; }
  const over = $("gpkOverBox");
  if (over) over.hidden = !s.preview.results.some(o => o.exists && s.picked.has(o.id));
  gpkSay(n === 0 ? "Choose at least one item." : gpkNoneNew() ? "Every selected item is already here, so nothing would be imported. Choose “Replace them”, or select other items."
    : n === 1 ? `1 of ${num(of)} selected.` : `${num(n)} of ${num(of)} selected.`);
}

/** Whether Import would do nothing: every ticked item is here, and what is here is left as it is. */
const gpkNoneNew = () => {
  const s = gpkState;
  if (s.way !== "import" || !s.picked.size || gpkReplaces()) return false;
  return s.preview.results.every(o => o.exists || !s.picked.has(o.id));
};
const gpkReplaces = () => document.querySelector("#gpkBody input[name=gpkOver]:checked")?.value === "replace";

async function gpkExport() {
  const s = gpkState, go = $("gpkGo");
  if (gpkIsBusy(go) || !$("gpkName")) return;
  const name = $("gpkName").value.trim();
  if (!s.picked.size) { gpkSay("Choose at least one item.", true); $("gpkAll").focus(); return; }
  if (!name) { gpkRefuse($("gpkName"), "Type a name for the package."); return; }
  gpkBusy(go, true);
  gpkSay("Starting…");
  try {
    const job = await gpkRest(`community/groups/${s.id}/export`, {
      async: "true", outputFilename: name, itemIdList: s.picked.size === s.offers.length ? "" : [...s.picked].join(","),
      ...gpkFolderAsked("exportContentFolderId", "exportContentFolder"),
    });
    gpkStart(s, job);
  } catch (e) {
    gpkBusy(go, false);
    gpkSay(e.message || String(e), true);
  }
}

/* ------------------------------------------------------------------------------------------------------------- import */

async function gpkLoadImport() {
  const s = gpkState;
  $("gpkBody").innerHTML = `<p class="hint">Looking for packages in your content…</p>`;
  gpkFoot(`<button type="button" class="primary" id="gpkNext" aria-disabled="true">Next</button>`);
  const [docs] = await Promise.all([api("/content/documents").catch(() => null), gpkFoldersRead()]);
  if (s !== gpkState) return;
  if (docs?.accepted) docRules = { ...docRules, packageMaximumBytes: docs.packageMaximumBytes || docRules.packageMaximumBytes };
  s.packages = (docs?.documents || []).filter(d => d.kind === "epk").sort((a, b) => String(b.modified || "").localeCompare(String(a.modified || "")));
  const some = s.packages.length > 0;
  gpkTop();
  $("gpkBody").innerHTML = `
    <p class="hint">Puts the items of an export package (.epk) into this group. The items become yours, and the group's members
      can open them.</p>
    ${some ? `<fieldset class="offered"><legend>Where the package is</legend>
      <label class="check"><input type="radio" name="gpkFrom" value="content" checked> <span>In Content</span></label>
      <label class="check"><input type="radio" name="gpkFrom" value="device"> <span>On this device</span></label></fieldset>` : ""}
    <div class="stacked" id="gpkPackBox"${some ? "" : " hidden"}><label for="gpkPack">Package</label>
      <select id="gpkPack">${s.packages.map(d => `<option value="${h(d.id)}" translate="no"${d.id === s.pack ? " selected" : ""}>${h(d.title || d.fileName)}</option>`).join("")}</select></div>
    <div class="stacked" id="gpkFileBox"${some ? " hidden" : ""}><label for="gpkFile">Package file</label>
      <input type="file" id="gpkFile" accept=".epk">
      <p class="hint">The file is added to your content first, where only you can see it.</p></div>`;
  gpkBusy($("gpkNext"), false);
}

async function gpkNext() {
  const s = gpkState, go = $("gpkNext");
  if (gpkIsBusy(go)) return;
  const device = $("gpkPackBox").hidden;
  const file = device ? $("gpkFile").files?.[0] : null;
  const most = Math.max(docRules.maximumBytes, docRules.packageMaximumBytes || 0);
  if (device && !file) { gpkRefuse($("gpkFile"), "Choose a file first."); return; }
  if (file && !/\.epk$/i.test(file.name)) { gpkRefuse($("gpkFile"), "Choose an export package, a file that ends in .epk."); return; }
  if (file && file.size > most) { gpkRefuse($("gpkFile"), `The file is larger than this server takes (${docLimitSaid(most)}).`); return; }

  gpkBusy(go, true);
  try {
    if (file) {
      // A package is a zip, and a file that is not one is known by its first bytes before any of it is sent.
      const head = new Uint8Array(await file.slice(0, 4).arrayBuffer());
      if (s !== gpkState) return;
      if (head[0] !== 0x50 || head[1] !== 0x4b || head[2] !== 3 || head[3] !== 4) {
        gpkBusy(go, false);
        gpkRefuse($("gpkFile"), "This file is not an export package, or it is damaged.");
        return;
      }
      gpkSay("Sending the file…");
      $("gpkSays").insertAdjacentHTML("beforeend", ` <progress id="gpkBar" max="1" value="0" aria-label="Sending the file"></progress>`);
      const form = new FormData();
      form.append("file", file);
      form.append("title", docTitleOf(file.name) || file.name);
      form.append("sharing", "private");
      const made = await sendDocument("POST", "/content/documents", form, $("gpkBar"));
      if (s !== gpkState) return;
      s.pack = made.id;
      s.uploads.add(made.id);
    } else s.pack = $("gpkPack").value;
    gpkSay("Reading the package…");
    const results = [];
    let page = null;
    for (let start = 1; start > 0;) {
      page = await gpkRest(`community/groups/${s.id}/importPreview/${s.pack}?f=json&num=100&start=${start}`);
      if (s !== gpkState) return;
      results.push(...page.results);
      start = page.nextStart;
    }
    s.preview = { ...page, results };
    // The same package read again keeps what was chosen for it; another starts with everything.
    if (s.chosen?.pack !== s.pack) s.chosen = null;
    s.picked = new Set(results.map(o => o.id).filter(id => !s.chosen || s.chosen.picked.has(id)));
    gpkDrawImport();
  } catch (e) {
    if (s !== gpkState || !$("gpkNext")) return;
    gpkBusy(go, false);
    gpkSay(e.message || String(e), true);
  }
}

/** What was chosen for the package, for when it is read again after Back. */
const gpkRemember = () => {
  const s = gpkState;
  if ($("gpkKeep")) s.chosen = { pack: s.pack, picked: new Set(s.picked), replace: gpkReplaces(), keep: $("gpkKeep").checked, folder: $("gpkFolder").value };
};

function gpkDrawImport() {
  const s = gpkState, about = s.preview.packageSummary || {}, from = about.sourcePortalInfo || {}, was = s.chosen;
  if (!s.preview.results.length) {
    $("gpkBody").innerHTML = `<p id="gpkEnd" tabindex="-1">This package has no items.</p>`;
    $("gpkFoot").innerHTML = `<button type="button" class="ghost" id="gpkBack">Back</button>
      <button type="button" class="primary" id="gpkCancel">Close</button>`;
    gpkTop();
    $("gpkEnd").focus();
    return;
  }
  gpkFoot(`<button type="button" class="ghost" id="gpkBack">Back</button>
    <button type="button" class="primary" id="gpkGo">Import</button>`);
  $("gpkBody").innerHTML = `
    <dl class="gpkabout">
      <div><dt>Group</dt><dd dir="auto" translate="no">${h(about.groupTitle || "—")}</dd></div>
      <div><dt>Source server</dt><dd dir="auto" translate="no">${h(from.name || "")}${from.httpsUrl ? ` <span class="hint" dir="ltr">${h(from.httpsUrl)}</span>` : ""}</dd></div>
      <div><dt>Made</dt><dd>${about.packageCreated ? h(new Date(about.packageCreated).toLocaleString()) : "—"}</dd></div>
    </dl>
    <fieldset class="offered gpklist"><legend>Items to import</legend>
      <label class="check gpkall"><input type="checkbox" id="gpkAll" checked> <span>All items</span></label>
      <div class="gpkrows" id="gpkRows">${s.preview.results.map(o => gpkRow(o, true)).join("")}</div>
    </fieldset>
    <fieldset class="offered" id="gpkOverBox"><legend>Items that are already here</legend>
      <label class="check"><input type="radio" name="gpkOver" value=""${was?.replace ? "" : " checked"}>
        <span><b>Leave them as they are</b><span class="hint">They are not imported again.</span></span></label>
      <label class="check"><input type="radio" name="gpkOver" value="replace"${was?.replace ? " checked" : ""}>
        <span><b>Replace them</b><span class="hint">What was changed here since is lost. Their ids and addresses stay.</span></span></label></fieldset>
    <div class="stacked"><label for="gpkFolder">Folder of your content</label>
      <select id="gpkFolder">${gpkFolders()}</select></div>
    <label class="check gpkkeep"><input type="checkbox" id="gpkKeep"${(was ? was.keep : !s.uploads.has(s.pack)) ? " checked" : ""}>
      <span><b>Keep the package in Content</b><span class="hint">Without this it is deleted when every item was imported.</span></span></label>`;
  if (was?.folder && [...$("gpkFolder").options].some(o => o.value === was.folder)) $("gpkFolder").value = was.folder;
  gpkCount();
  gpkTop();
  $("gpkTitle").focus({ preventScroll: true });
}

async function gpkImport() {
  const s = gpkState, go = $("gpkGo");
  if (gpkIsBusy(go)) return;
  if (!s.picked.size) { gpkSay("Choose at least one item.", true); $("gpkAll").focus(); return; }
  if (gpkNoneNew()) { gpkCount(); $("gpkSays").classList.replace("hint", "bad-inline"); document.querySelector("#gpkBody input[name=gpkOver]:checked").focus(); return; }
  gpkBusy(go, true);
  gpkSay("Starting…");
  try {
    const job = await gpkRest(`community/groups/${s.id}/import`, {
      async: "true", itemId: s.pack, itemIdList: s.picked.size === s.preview.results.length ? "" : [...s.picked].join(","),
      overwriteExistingItems: String(!$("gpkOverBox").hidden && gpkReplaces()),
      keepPackageItemAfterImport: String($("gpkKeep").checked), ...gpkFolderAsked("folderId", "importContentFolder"),
    });
    gpkStart(s, job);
  } catch (e) {
    gpkBusy(go, false);
    gpkSay(e.message || String(e), true);
  }
}

/* ------------------------------------------------------------------------------------------------------- how it goes */

function gpkStart(s, job) {
  const going = { way: s.way, group: s.id, title: s.title, job: job.jobId, key: job.key, progress: 0, status: "queued" };
  gpkGoing.set(s.id, going);
  gpkKeep();
  s.job = going;
  gpkDrawGoing(going);
  gpkWatch(going);
}

/** How it goes; and, where the other way was asked for, why that one is not open. */
function gpkDrawGoing(going, asked = going.way) {
  $("gpkBody").innerHTML = `<p id="gpkDoing" tabindex="-1">${going.way === "export" ? "Exporting the items…" : "Importing the items…"}</p>
    <progress id="gpkMeter" max="100" value="${going.progress || 0}" aria-labelledby="gpkDoing"></progress>
    <p class="hint">You can close this window. The server goes on, and you are told when it is done.</p>
    ${asked === going.way ? "" : `<p class="hint">${asked === "import" ? "An export of this group is still going on. You can import when it has ended."
      : "An import into this group is still going on. You can export when it has ended."}</p>`}
    <p class="hint" id="gpkLost" role="status" aria-live="polite"></p>`;
  $("gpkFoot").innerHTML = `<button type="button" class="primary" id="gpkCancel">Close</button>`;
  gpkTop();
  $("gpkDoing").focus({ preventScroll: true });
}

/** Asks how it goes until it has ended. A lost connection is waited out: the job is the server's. */
async function gpkWatch(going) {
  for (let lost = 0; ;) {
    await new Promise(done => setTimeout(done, lost ? 5000 : 1000));
    let now;
    try {
      now = await gpkRest(`portals/self/jobs/${going.job}?f=json&key=${encodeURIComponent(going.key)}`);
      if (lost && gpkShows(going) && $("gpkLost")) $("gpkLost").textContent = "";
      lost = 0;
    } catch {
      lost++;
      if (lost === 2 && gpkShows(going) && $("gpkLost")) $("gpkLost").textContent = "The connection is lost. Trying again…";
      if (lost < 24) continue;
      // Not a failure: the server may well have finished it.
      now = { status: "unknown" };
    }
    going.progress = now.progress || 0;
    if (now.status !== "completed" && now.status !== "failed" && now.status !== "unknown") {
      const bar = gpkShows(going) && $("gpkMeter");
      if (bar) bar.value = going.progress;
      continue;
    }
    going.now = now;
    gpkKeep();
    if (gpkShows(going)) gpkDrawDone(going, now); else gpkTell(going, now);
    if (going.way === "import" && groupNow?.id === going.group && $("view-group").classList.contains("on")) refreshGroup();
    return;
  }
}

const gpkShows = going => $("gpkDialog").open && gpkState?.job === going;

/** What was done, by the names of the way that was taken. */
const gpkOutcome = (way, now) => {
  const o = now.outcome || {};
  return way === "export"
    ? { done: o.itemsExported || [], left: o.itemsSkipped || [], failed: o.itemsFailedExport || [] }
    : { done: o.itemsImported || [], left: o.itemsSkipped || [], failed: o.itemsFailedImport || [] };
};

const gpkHeadline = (way, now) => {
  const { done } = gpkOutcome(way, now), n = done.length;
  if (now.status === "unknown") return "The connection was lost, so how it ended is not known. Look in the group's content.";
  if (now.status === "failed") return way === "export" ? "The export failed." : "The import failed.";
  if (way === "export") return n === 0 ? "Nothing was exported." : n === 1 ? "1 item was exported." : `${num(n)} items were exported.`;
  return n === 0 ? "Nothing was imported." : n === 1 ? "1 item was imported." : `${num(n)} items were imported.`;
};

/** The same with the group's name in it, for where the dialog is not. Each a sentence of its own, as languages order them. */
const gpkToldOf = (going, now) => {
  const { done, left, failed } = gpkOutcome(going.way, now), n = done.length, of = going.title, not = failed.length + left.length;
  if (now.status === "unknown") return `The connection was lost, so how the work on “${of}” ended is not known. Look in the group's content.`;
  if (now.status === "failed") return going.way === "export" ? `The export from “${of}” failed.` : `The import into “${of}” failed.`;
  // Some done and some not is one sentence: "1 item was exported" alone said nothing of the ones that were not.
  if (n > 0 && not > 0) return going.way === "export"
    ? `Exported from “${of}”: ${num(n)}. Not exported: ${num(not)}. Open Export content in the group to see why.`
    : `Imported into “${of}”: ${num(n)}. Not imported: ${num(not)}. Open Import content in the group to see why.`;
  if (going.way === "export")
    return n === 0 ? `Nothing was exported from “${of}”.` : n === 1 ? `1 item was exported from “${of}”.` : `${num(n)} items were exported from “${of}”.`;
  return n === 0 ? `Nothing was imported into “${of}”.` : n === 1 ? `1 item was imported into “${of}”.` : `${num(n)} items were imported into “${of}”.`;
};

/** Said where the member is, when the dialog is not. */
function gpkTell(going, now) {
  const { done, failed } = gpkOutcome(going.way, now);
  toast(gpkToldOf(going, now), now.status === "completed" && done.length > 0 && !failed.length);
}

function gpkDrawDone(going, now) {
  // Shown is told: the next opening starts afresh.
  gpkGoing.delete(going.group);
  gpkKeep();
  const { done, left, failed } = gpkOutcome(going.way, now), item = now.result?.itemId;
  const noted = done.filter(l => l.notes?.length);
  const ended = now.status === "failed" ? (now.messages || []).slice(-1)[0] : "";
  $("gpkBody").innerHTML = `
    <p class="gpkend${now.status === "failed" || failed.length ? " bad-inline" : ""}" id="gpkEnd" tabindex="-1">${h(gpkHeadline(going.way, now))}</p>
    ${ended ? `<p>${h(ended)}</p>` : ""}
    ${item ? `<p>The package is in your content, and only you can see it. <a href="#/item/${h(item)}" id="gpkItem">Open its page</a></p>` : ""}
    ${failed.length ? `<h4>${failed.length === 1 ? "1 item failed" : `${num(failed.length)} items failed`}</h4>${gpkLines(failed)}` : ""}
    ${left.length ? `<h4>${left.length === 1 ? "1 item was left out" : `${num(left.length)} items were left out`}</h4>${gpkLines(left)}` : ""}
    ${noted.length ? `<h4>To know about what was imported</h4>${gpkLines(noted)}` : ""}
    ${going.way === "import" && failed.length ? `<p class="hint">The package is still in Content, so you can try again.</p>` : ""}`;
  $("gpkFoot").innerHTML = `<p class="hint fill" id="gpkSays" role="status" aria-live="polite"></p>
    ${item ? `<button type="button" class="ghost" id="gpkCancel">Close</button>
      <button type="button" class="primary" id="gpkDownload" data-id="${h(item)}">Download</button>`
    : `<button type="button" class="primary" id="gpkCancel">Close</button>`}`;
  // The sentence itself, not the title: what it came to is then the first thing heard.
  gpkTop();
  $("gpkEnd").focus({ preventScroll: true });
}

/** The jobs this tab had when its page was loaded again: asked after as before, and their end is said. */
function gpkResume() {
  let kept = [];
  try { kept = JSON.parse(sessionStorage.getItem("gis-group-packages") || "[]"); } catch { /* nothing kept that can be read */ }
  for (const going of Array.isArray(kept) ? kept : []) {
    if (!going?.group || !going.job || gpkGoing.has(going.group)) continue;
    gpkGoing.set(going.group, going);
    if (!going.now) gpkWatch(going);
  }
}

/* ------------------------------------------------------------------------------------------------------------- events */

document.addEventListener("click", event => {
  const t = event.target instanceof Element ? event.target.closest("#groupExport, #groupImport, #gpkDialog button, #gpkItem") : null;
  if (!t) return;
  if (t.id === "groupExport") gpkOpen("export");
  else if (t.id === "groupImport") gpkOpen("import");
  else if (t.id === "gpkCancel" || t.id === "gpkClose" || t.id === "gpkItem") $("gpkDialog").close();
  else if (t.id === "gpkGo") { if (gpkState.way === "export") gpkExport(); else gpkImport(); }
  else if (t.id === "gpkNext") gpkNext();
  else if (t.id === "gpkAgain") { $("gpkTitle").focus(); gpkLoadExport(); }
  else if (t.id === "gpkBack") { gpkRemember(); gpkLoadImport().then(() => $("gpkTitle").focus({ preventScroll: true })); }
  else if (t.id === "gpkDownload") downloadDocument(t.dataset.id, $("gpkSays"));
});

document.addEventListener("change", event => {
  const t = event.target;
  if (!(t instanceof Element) || !t.closest("#gpkDialog")) return;
  if (t.id === "gpkAll") {
    document.querySelectorAll("#gpkRows [data-gpk]").forEach(b => { b.checked = t.checked; });
    gpkState.picked = new Set(t.checked ? [...document.querySelectorAll("#gpkRows [data-gpk]")].map(b => b.dataset.gpk) : []);
    gpkCount();
  } else if (t.dataset?.gpk) {
    if (t.checked) gpkState.picked.add(t.dataset.gpk); else gpkState.picked.delete(t.dataset.gpk);
    gpkCount();
  } else if (t.name === "gpkFrom") {
    $("gpkPackBox").hidden = t.value !== "content";
    $("gpkFileBox").hidden = t.value === "content";
  } else if (t.name === "gpkOver") gpkCount();
});

document.addEventListener("input", event => {
  const t = event.target;
  if (!(t instanceof Element) || !t.closest("#gpkDialog") || !t.hasAttribute("aria-invalid")) return;
  t.removeAttribute("aria-invalid");
  t.removeAttribute("aria-describedby");
  if (gpkState?.way === "export") gpkCount(); else gpkSay("");
});

$("gpkDialog").addEventListener("keydown", event => {
  if (event.key === "Enter" && event.target.id === "gpkName") { event.preventDefault(); gpkExport(); }
});

$("gpkDialog").addEventListener("close", () => {
  // A file still being sent stops with the window: nothing was asked of it yet.
  if ($("gpkBar")) docUploading?.abort();
  const back = gpkState?.back;
  // A package sent and then not imported is in Content, and leaving says so rather than leaving it to be found.
  if (gpkState?.uploads.size && !gpkState.job) toast("The package you sent stays in your content.");
  gpkState = null;
  $("gpkBody").innerHTML = "";
  if (back?.isConnected && !back.hidden) back.focus();
  else if ($("view-group").classList.contains("on") && !$("groupImport").hidden) $("groupImport").focus();
});

gpkResume();
