/* ---- Hosted join views — ADR-368 §5.6 -------------------------------------------------------------------------------
 * A service page's More menu offers Create join view beside Create view, and uses the same dialog frame: which layer or
 * table is joined, which fields must be equal, what happens when more than one row matches, and which fields are shown.
 *
 * The server judges and names everything; this page only keeps the choices from being impossible. The names it lists for
 * the filter follow the server's rule for two fields of one name (AdminEndpoints.Joins.cs, NameJoined).
 *
 * A classic script: it shares console.js's global namespace, so every name here starts with `join`, and it uses
 * console.js's `$`, `h`, `api`, `serviceItem`, `serviceLayers`, `layerNamed`, `viewMade` and `servicePage`.
 */

/** The hosted layers and tables the caller may join, read when the dialog opens. */
let joinLayers = [];

/** What the dialog holds: this layer's fields, the joined one's, and the choices made in rows. */
let joinState = null;

/** The figures a summary can ask for, and the kinds of field each takes. */
const JOIN_FIGURES = [
  ["sum", "Sum", ["number"]],
  ["avg", "Average", ["number"]],
  ["min", "Minimum", ["number", "date", "text"]],
  ["max", "Maximum", ["number", "date", "text"]],
  ["stddev", "Standard deviation", ["number"]],
  ["count", "Count of values", ["number", "date", "text", "id"]],
];

/** What kind of value a field holds, as the server compares them; empty for one that cannot be compared. */
const joinFamily = type => /SmallInteger|Integer|BigInteger|Single|Double|OID/.test(type || "") ? "number"
  : /Date|Timestamp|TimeOnly/.test(type || "") ? "date" : /GUID|GlobalID/.test(type || "") ? "id" : /String/.test(type || "") ? "text" : "";

/** A field's label with its name behind it, when the two differ. */
const joinLabel = f => (f.alias && f.alias !== f.name ? `${f.alias} (${f.name})` : f.name);

/** Options of a field select. Names are data, so they are not translated. */
const joinOptions = (fields, picked) => fields.map(f =>
  `<option value="${h(f.name)}" translate="no"${f.name === picked ? " selected" : ""}>${h(joinLabel(f))}</option>`).join("");

async function joinFieldsOf(service, layer) {
  const doc = await api(`/rest/services/${service.split("/").map(encodeURIComponent).join("/")}/FeatureServer/${encodeURIComponent(String(layer))}?f=json`);
  return { fields: (doc.fields || []).filter(f => !/Geometry/.test(f.type || "")), oid: doc.objectIdField };
}

async function joinOpen() {
  const item = serviceItem;
  const own = serviceLayers.filter(one => !(one.type || "").toLowerCase().includes("group") && layerNamed(one.name || "").hosted);
  if (!item || own.length === 0) return;

  $("createViewTitle").textContent = "Create join view";
  $("createViewBody").innerHTML = `<p class="hint">Loading your layers…</p>`;
  $("createViewFoot").innerHTML = `<p class="hint fill" id="createViewSays" role="status" aria-live="polite"></p>
    <button type="button" class="ghost" id="createViewCancel">Cancel</button>
    <button type="button" class="primary" id="joinGo">Create join view</button>`;
  $("joinGo").disabled = true;
  showCreateView();
  $("createViewTitle").focus();

  const body = $("createViewBody");
  try {
    const [layers, items] = await Promise.all([api("/admin/layers?mine=true"), api("/content/items")]);
    const views = new Set((items?.items || []).filter(i => i.isView).map(i => String(i.name).toLowerCase()));
    joinLayers = (layers?.layers || []).filter(l => l.hosted && l.manages && l.service && l.keptByServer !== "work"
      && !views.has(`${l.folder ? `${l.folder}/` : ""}${l.service}`.toLowerCase()))
      .sort((a, b) => a.service.localeCompare(b.service) || a.layerIndex - b.layerIndex);
    joinState = { own, layer: own[0].id, mine: null, theirs: null, target: null, on: [], figures: [], shown: new Map(), order: "", direction: "desc", filter: "" };
    joinState.mine = await joinFieldsOf(item.name, joinState.layer);
  } catch (e) {
    body.innerHTML = `<p class="hint">Your layers could not be read: ${h(e.message || String(e))}</p>`;
    return;
  }

  if (!$("createView").open || !$("joinGo")) return;

  if (joinChoices().length === 0) {
    body.innerHTML = `<p>There is no other hosted layer or table to join. Add one to Content first; a join view reads two layers that you manage.</p>`;
    return;
  }

  joinDraw();
  $("joinName").focus();
  $("joinName").select();
}

/** Whether a listed layer is the one whose features the view shows. */
const joinIsOwn = l => l.service === serviceItem?.bare && (l.folder || "") === (serviceItem?.folder || "")
  && String(l.layerIndex) === String(joinState.layer);

const joinChoices = () => joinLayers.filter(l => !joinIsOwn(l));

function joinDraw() {
  const item = serviceItem, s = joinState, many = s.own.length > 1;
  $("createViewBody").innerHTML = `
    <p class="hint">A join view shows the features of this layer with fields of another layer or table beside them. It is
      not a copy: an edit in either one shows in the view. The view itself is read only.</p>
    <div class="stacked"><label for="joinName">Name</label>
      <input type="text" id="joinName" maxlength="40" value="${h(`${item.bare}_join`.slice(0, 40))}" autocomplete="off" spellcheck="false"></div>
    ${many ? `<div class="stacked"><label for="joinLayer">Layer</label>
      <select id="joinLayer">${s.own.map(one => `<option value="${one.id}" translate="no">${h(one.name || String(one.id))}</option>`).join("")}</select></div>` : ""}
    <div class="stacked"><label for="joinWith">Join to</label>
      <select id="joinWith"></select></div>
    <div id="joinRest"></div>`;
  joinDrawChoices();
}

/** The select of what can be joined, without the layer itself. */
function joinDrawChoices() {
  $("joinWith").innerHTML = `<option value="">Choose a layer or table</option>` + joinChoices().map(l => {
    const alone = joinLayers.filter(o => o.service === l.service && o.folder === l.folder).length === 1 && l.name === l.service;
    // The folder too, where two folders hold a service of one name.
    const twice = joinLayers.some(o => o.service.toLowerCase() === l.service.toLowerCase() && o.folder !== l.folder);
    const at = twice && l.folder ? `${l.folder}/` : "";
    return `<option value="${h(l.id)}" translate="no">${h(at + (alone ? l.name : `${l.service} › ${l.name}`))}</option>`;
  }).join("");
  $("joinRest").innerHTML = "";
  $("joinGo").disabled = true;
}

async function joinPick(id) {
  const s = joinState;
  s.target = joinLayers.find(l => String(l.id) === String(id)) || null;
  s.theirs = null;
  $("joinGo").disabled = true;
  if (!s.target) { $("joinRest").innerHTML = ""; return; }
  createViewSay("Reading its fields…");
  const asked = s.target;
  try {
    const got = await joinFieldsOf(`${asked.folder ? `${asked.folder}/` : ""}${asked.service}`, asked.layerIndex);
    if (s !== joinState || s.target !== asked || !$("joinRest")) return;
    s.theirs = got;
  } catch (e) {
    if (s === joinState && s.target === asked) createViewSay(`Its fields could not be read: ${e.message || String(e)}`, true);
    return;
  }
  createViewSay("Choose the fields that must match.");
  // Nothing is guessed: two fields of one name are as often two different things, and a wrong pair makes a wrong view.
  s.on = [{ target: "", join: "" }];
  s.figures = [];
  s.order = "";
  // What was chosen of this layer's fields stands; the other layer's choices were another layer's.
  [...s.shown.keys()].filter(key => key[0] === "j").forEach(key => s.shown.delete(key));
  joinDrawRest();
  $("joinGo").disabled = false;
}

function joinDrawRest() {
  const s = joinState;
  $("joinRest").innerHTML = `
    <fieldset class="offered"><legend>Fields that must match</legend>
      <p class="hint">Choose the field in each layer that holds the same value, for example a station code in both.</p>
      <div id="joinPairs"></div>
      <button type="button" class="linkbtn" id="joinAddPair">Match another pair of fields</button>
    </fieldset>
    <fieldset class="offered"><legend>When more than one row matches</legend>
      <label class="check"><input type="radio" name="joinMode" value="first" checked>
        <span><b>Use one match</b><span class="hint">Each feature has one row, with the first match by the order you choose.</span></span></label>
      <label class="check"><input type="radio" name="joinMode" value="statistics">
        <span><b>Summarize the matches</b><span class="hint">Each feature has one row, with the number of matches and the figures you choose.</span></span></label>
      <label class="check"><input type="radio" name="joinMode" value="all">
        <span><b>Show every match</b><span class="hint">A feature is repeated for each match, so it is drawn and counted more than once.</span></span></label>
      <div id="joinHow"></div>
    </fieldset>
    <fieldset class="offered"><legend>Features without a match</legend>
      <label class="check"><input type="checkbox" id="joinKeep" checked>
        <span><b>Keep them</b><span class="hint">Their joined fields are empty.</span></span></label>
    </fieldset>
    <details id="joinShown"><summary id="joinShownSays"></summary>
      <div class="joinfields"></div>
    </details>
    <div class="stacked"><label for="joinFilter">Filter</label>
      <input type="text" id="joinFilter" value="${h(s.filter)}" placeholder="Leave empty to include every row" autocomplete="off" spellcheck="false" aria-describedby="joinFilterHint">
      <p class="hint fieldchips" id="joinFilterFields"></p>
      <p class="hint" id="joinFilterHint">${VIEW_FILTER_HINT}</p></div>
    <div class="stacked"><label for="joinSharing">Sharing</label>
      <select id="joinSharing">${scopeOptions()}</select></div>`;
  joinDrawPairs();
  joinDrawHow();
  joinDrawShown();
}

/** The field a pair can hold on the other side: one of the same kind, once this side is chosen. */
function joinDrawPairs() {
  const s = joinState;
  const mine = s.mine.fields.filter(f => joinFamily(f.type));
  $("joinPairs").innerHTML = s.on.map((pair, i) => {
    const kind = joinFamily(mine.find(f => f.name === pair.target)?.type);
    const theirs = s.theirs.fields.filter(f => joinFamily(f.type) && (!kind || joinFamily(f.type) === kind));
    return `<div class="joinpair" role="group" aria-label="Pair ${i + 1}">
      <div class="stacked"><label for="joinT${i}">Field of this layer</label><select id="joinT${i}" data-join-pair="${i}" data-side="target">
        <option value="">Choose a field</option>${joinOptions(mine, pair.target)}</select></div>
      <span class="joineq" aria-hidden="true">=</span>
      <div class="stacked"><label for="joinJ${i}">Field of the joined layer</label><select id="joinJ${i}" data-join-pair="${i}" data-side="join">
        <option value="">Choose a field</option>${joinOptions(theirs, pair.join)}</select></div>
      ${s.on.length > 1 ? `<button type="button" class="tiny ghost" data-join-drop="${i}" aria-label="Remove pair ${i + 1}">Remove</button>` : ""}</div>`;
  }).join("");
  $("joinAddPair").hidden = s.on.length >= 8;
}

const joinMode = () => document.querySelector("#createViewBody input[name=joinMode]:checked")?.value || "first";

/** The part under the three ways: the order of the first match, or the figures. */
function joinDrawHow() {
  const s = joinState, mode = joinMode();
  const box = $("joinHow");
  if (mode === "first") {
    box.innerHTML = `<div class="joinpair"><div class="stacked"><label for="joinOrder">Order matches by</label>
        <select id="joinOrder"><option value="">The order they were added</option>${joinOptions(s.theirs.fields.filter(f => /number|date|text/.test(joinFamily(f.type)) && f.name !== s.theirs.oid), s.order)}</select></div>
      <div class="stacked" id="joinDirectionBox"><label for="joinDirection">Which match to use</label>
        <select id="joinDirection"><option value="desc">Largest or latest</option><option value="asc"${s.direction === "asc" ? " selected" : ""}>Smallest or earliest</option></select></div></div>`;
    joinOrderState();
  } else if (mode === "statistics") {
    box.innerHTML = `<p class="hint">The number of matches is always shown, as <code>${h(joinNames().count)}</code>.</p>
      <div id="joinFigures"></div>
      <button type="button" class="linkbtn" id="joinAddFigure">Add a figure</button>`;
    joinDrawFigures();
  } else box.innerHTML = "";
}

/** Without a field to order by there is no direction to choose. */
function joinOrderState() { const d = $("joinDirectionBox"); if (d) d.hidden = !$("joinOrder").value; }

function joinDrawFigures() {
  const s = joinState;
  $("joinFigures").innerHTML = s.figures.map((one, i) => {
    const takes = JOIN_FIGURES.find(f => f[0] === one.type)[2];
    const fields = s.theirs.fields.filter(f => takes.includes(joinFamily(f.type)));
    const used = s.figures.filter(f => f !== one && f.type === one.type).map(f => f.field);
    if (!fields.some(f => f.name === one.field)) one.field = (fields.find(f => f.name !== s.theirs.oid && !used.includes(f.name) && !s.on.some(p => p.join === f.name))
      || fields.find(f => f.name !== s.theirs.oid && !used.includes(f.name)) || fields.find(f => f.name !== s.theirs.oid && !s.on.some(p => p.join === f.name)) || fields.find(f => f.name !== s.theirs.oid) || fields[0])?.name || "";
    return `<div class="joinpair" role="group" aria-label="Figure ${i + 1}"><div class="stacked"><label for="joinS${i}">Figure</label><select id="joinS${i}" data-join-figure="${i}" data-side="type">${
      JOIN_FIGURES.map(f => `<option value="${f[0]}"${f[0] === one.type ? " selected" : ""}>${f[1]}</option>`).join("")}</select></div>
      <div class="stacked"><label for="joinF${i}">Field of the joined layer</label><select id="joinF${i}" data-join-figure="${i}" data-side="field">${joinOptions(fields, one.field)}</select></div>
      <button type="button" class="tiny ghost" data-join-undo="${i}" aria-label="Remove figure ${i + 1}">Remove</button></div>`;
  }).join("");
  joinDrawChips();
}

/**
 * Which fields are shown: this layer's, and the joined one's unless they are summarised. A box somebody changed stays as
 * they left it however often the list is drawn again: one unticked came back ticked, and a field its owner had hidden was
 * published (ux review 2026-12-27).
 */
function joinDrawShown() {
  const s = joinState, sum = joinMode() === "statistics";
  const matched = new Set(s.on.map(p => p.join));
  const list = (side, fields, off) => fields.map(f => `<label class="check"><input type="checkbox" data-join-show="${side}" value="${h(f.name)}"${
    (s.shown.get(`${side}:${f.name}`) ?? !off(f)) ? " checked" : ""}><span translate="no">${h(joinLabel(f))}</span></label>`).join("");
  const id = /OID|GlobalID/;
  document.querySelector("#joinShown .joinfields").innerHTML = `
    <fieldset class="offered"><legend>Of this layer</legend>${list("target", s.mine.fields.filter(f => !id.test(f.type)), () => false)}</fieldset>
    ${sum ? "" : `<fieldset class="offered"><legend>Of the joined layer</legend>${list("join", s.theirs.fields.filter(f => !id.test(f.type)), f => matched.has(f.name))}</fieldset>`}`;
  joinDrawChips();
}

/** The closed list says how many it holds. */
function joinShownCount() {
  const boxes = [...document.querySelectorAll("#createViewBody [data-join-show]")];
  $("joinShownSays").textContent = `Fields to show (${boxes.filter(b => b.checked).length} of ${boxes.length})`;
}

const joinShown = side => [...document.querySelectorAll(`#createViewBody [data-join-show="${side}"]:checked`)].map(b => b.value);

/** The names the view's fields will have: this layer's keep theirs, and a joined one that is taken gets a number. */
function joinNames() {
  const s = joinState;
  const own = s.mine.fields.filter(f => f.name === s.mine.oid || /GlobalID/.test(f.type) || joinShown("target").includes(f.name)).map(f => f.name);
  const taken = new Set([...own, "xmin", "geom"].map(n => n.toLowerCase()));
  const free = name => {
    let one = name;
    for (let i = 1; taken.has(one.toLowerCase()); i++) one = `${name}_${i}`;
    taken.add(one.toLowerCase());
    return one;
  };
  const sum = joinMode() === "statistics";
  const count = free("join_count");
  const theirs = sum ? [count, ...s.figures.filter(f => f.field).map(f => free(`${f.type}_${f.field}`))] : (taken.delete(count), joinShown("join").map(free));
  return { count, all: [...own.filter(n => n !== s.mine.oid && !/^globalid$/i.test(n)), ...theirs] };
}

function joinDrawChips() {
  const chips = $("joinFilterFields");
  if (!chips) return;
  joinShownCount();
  chips.innerHTML = `<span>${"Fields:"}</span> ${joinNames().all.map(n => `<button type="button" class="linkbtn" translate="no" data-insert-field="${h(n)}" data-into="#joinFilter">${h(n)}</button>`).join(" ")}`;
}

async function joinCreate() {
  const item = serviceItem, s = joinState;
  const stop = (sentence, id) => createViewSay(sentence, true, $(id));
  const name = $("joinName").value.trim();
  if (!/^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$/.test(name)) { stop("Use letters, digits, _ and -, starting with a letter or digit.", "joinName"); return; }
  const open = s.on.findIndex(p => !p.target || !p.join);
  if (open >= 0) { stop("Choose both fields that must match.", s.on[open].target ? `joinJ${open}` : `joinT${open}`); return; }

  const mode = joinMode(), order = $("joinOrder")?.value;
  const go = $("joinGo");
  if (createViewBusy(go)) return;
  createViewBusy(go, true);
  createViewSay("Creating the join view…");
  try {
    const made = await api(`/admin/services/${encodeURIComponent(item.bare)}/joins?folder=${encodeURIComponent(item.folder || "")}`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        name, layer: Number(s.layer), joinService: s.target.service, joinFolder: s.target.folder || "", joinLayer: s.target.layerIndex,
        type: $("joinKeep").checked ? "left" : "inner", mode, on: s.on,
        targetFields: joinShown("target"),
        fields: mode === "statistics" ? null : joinShown("join").map(f => ({ name: f })),
        order: mode === "first" && order ? [{ field: order, descending: $("joinDirection").value === "desc" }] : null,
        statistics: mode === "statistics" ? s.figures.filter(f => f.field) : null,
        definition: $("joinFilter").value.trim() || null, sharing: $("joinSharing").value,
      }),
    });
    // A join on the wrong fields makes a view whose joined fields are all empty, and nothing else about it is odd.
    joinUnmatched = made?.matched === false ? `${made.folder ? `${made.folder}/` : ""}${made.name}` : "";
    $("createView").close();
    viewMade(made?.name || name, made?.folder ?? item.folder);
  } catch (e) {
    createViewBusy(go, false);
    const about = viewRefusalOf(e.message);
    createViewSay(e.message || String(e), true, about ? $(about === "name" ? "joinName" : "joinFilter") : null);
  }
}

/** The join view just made in which nothing matched, by its address. */
let joinUnmatched = "";

/** What a join view's page says under View of: what is joined, on which fields, and how the matches are shown. */
function joinSaid(join) {
  if (!join) return "";
  const where = (join.on || []).map(p => `<code translate="no">${h(p.target)} = ${h(p.join)}</code>`).join(", ");
  const way = join.mode === "statistics" ? "The matches are summarized for each feature."
    : join.mode === "all" ? "A feature is repeated for each match." : "One match is shown for each feature.";
  const named = join.layerName && join.layerName !== join.service ? `${join.service} › ${join.layerName}` : join.service || "";
  const to = "Joined to:", on = "Matching fields:";
  const none = joinUnmatched && joinUnmatched === serviceItem?.name;
  return `${none ? `<li class="bad-inline"><span>${"No feature has a match."}</span> <span>${"Check the matching fields."}</span></li>` : ""}<li>${to} ${join.service ? `<a href="${servicePage(join.service, join.folder)}" translate="no">${h(named)}</a>` : "a deleted service"}</li>
    <li class="joinon">${on} ${where}</li>
    <li class="joinway">${way}</li>
    <li class="joinway">${join.type === "inner" ? "Features without a match are left out." : "Features without a match are kept."}</li>`;
}

document.addEventListener("click", e => {
  const t = e.target instanceof Element ? e.target.closest("button") : null;
  if (!t) return;
  if (t.id === "createJoinOpen") { t.closest("details")?.removeAttribute("open"); joinOpen(); return; }
  if (t.id === "joinGo") { joinCreate(); return; }
  if (!joinState) return;
  if (t.id === "joinAddPair") {
    joinState.on.push({ target: "", join: "" });
    joinDrawPairs();
    $(`joinT${joinState.on.length - 1}`).focus();
  } else if (t.dataset.joinDrop !== undefined) {
    joinState.on.splice(Number(t.dataset.joinDrop), 1);
    joinDrawPairs();
    joinDrawShown();
    $(`joinT${Math.min(Number(t.dataset.joinDrop), joinState.on.length - 1)}`).focus();
  } else if (t.id === "joinAddFigure") {
    joinState.figures.push({ type: joinState.theirs.fields.some(f => joinFamily(f.type) === "number" && f.name !== joinState.theirs.oid) ? "sum" : "count", field: "" });
    joinDrawFigures();
    $(`joinS${joinState.figures.length - 1}`).focus();
  } else if (t.dataset.joinUndo !== undefined) {
    joinState.figures.splice(Number(t.dataset.joinUndo), 1);
    joinDrawFigures();
    ($(`joinS${Math.min(Number(t.dataset.joinUndo), joinState.figures.length - 1)}`) || $("joinAddFigure")).focus();
  }
});

document.addEventListener("change", async e => {
  const t = e.target;
  if (!(t instanceof Element) || !joinState || !t.closest("#createViewBody")) return;
  if (t.id === "joinLayer") {
    joinState.layer = Number(t.value);
    joinState.target = joinState.theirs = null;
    $("joinRest").innerHTML = "";
    $("joinGo").disabled = true;
    const s = joinState, layer = s.layer;
    try { const got = await joinFieldsOf(serviceItem.name, layer); if (s.layer === layer) { s.mine = got; if ($("joinWith")) joinDrawChoices(); } }
    catch (x) { createViewSay(`Its fields could not be read: ${x.message || String(x)}`, true); }
  } else if (t.id === "joinWith") joinPick(t.value);
  else if (t.dataset.joinPair !== undefined) {
    const pair = joinState.on[Number(t.dataset.joinPair)];
    pair[t.dataset.side] = t.value;
    if (t.dataset.side === "target") {
      const kind = joinFamily(joinState.mine.fields.find(f => f.name === pair.target)?.type);
      if (kind && joinFamily(joinState.theirs.fields.find(f => f.name === pair.join)?.type) !== kind) pair.join = "";
    }
    joinDrawPairs();
    joinDrawShown();
    $(t.id)?.focus();
  } else if (t.name === "joinMode") { joinDrawHow(); joinDrawShown(); }
  else if (t.id === "joinOrder") { joinState.order = t.value; joinOrderState(); }
  else if (t.id === "joinDirection") joinState.direction = t.value;
  else if (t.dataset.joinFigure !== undefined) {
    joinState.figures[Number(t.dataset.joinFigure)][t.dataset.side] = t.value;
    joinDrawFigures();
    $(t.id)?.focus();
  } else if (t.dataset.joinShow) { joinState.shown.set(`${t.dataset.joinShow}:${t.value}`, t.checked); joinDrawChips(); }
});

document.addEventListener("input", e => { if (joinState && e.target?.id === "joinFilter") joinState.filter = e.target.value; });
