/*
  The parcel fabric of a hosted feature service — ADR-371 §5.8. Two things in one file:

  1. Settings › Feature layer › Parcels: whether the service has a parcel fabric, and the way into it.
  2. The Parcels dialog: how many parcels there are, whether they are validated and what is wrong, its set-up, and making
     parcels of polygons that are there already.

  Parcels are drawn, divided and merged in ArcGIS Pro, through `ParcelFabricServer`. What this page changes goes through
  `ValidationServer`, the layers' own edits, and the owner's set-up under `/admin/services/{name}/parcels`.

  Its own file, and every name in it starts with `pcl`: Studio's classic scripts share one namespace. It uses console.js's
  `$`, `h`, `api`, `num`, `toast`, `serviceItem`, `serviceDoc` and `askServerConfirm`.
*/
(function (root) {
  "use strict";

  const pclList = v => (Array.isArray(v) ? v : []);
  const PCL_GOING = ["copying", "building", "undoing"];
  const pclRuns = load => !!load && PCL_GOING.includes(load.status);

  // ------------------------------------------------------------------------------------------------------- the pure half

  /** The fabric of a service as its layer 500000 describes it, for everybody who may read it. */
  function pclRead(doc) {
    return { name: doc.name || "", system: doc.systemLayers || {},
      types: pclList(doc.parcelTypes).map(t => ({ name: t.name, polygons: t.polygonLayerId, lines: t.lineLayerId, administrative: !!t.isAdministrative, strata: !!t.isStrata })) };
  }

  /** The set-up that is edited: what is there, or one parcel type without a name. */
  const pclDraft = (definition, title, candidates) => ({
    name: definition?.name || title || "", wkid: "",
    types: definition ? pclList(definition.types).map(t => ({ name: t.name, administrative: !!t.administrative, strata: !!t.strata, polygonLayerId: t.polygonLayerId, lineLayerId: t.lineLayerId, there: true }))
      : [{ name: candidates.length === 1 ? candidates[0].name.slice(0, 40) : "", administrative: false, strata: false, polygonLayerId: candidates.length === 1 ? candidates[0].id : null, lineLayerId: null }],
  });

  /** What is not right in a set-up: the control it is about, and the sentence. Null when it may be sent. */
  function pclWrong(draft, needsWkid) {
    if (!draft.name.trim()) return { at: "pcl-name", say: "Give the parcel fabric a name." };
    if (draft.name.trim().length > 64) return { at: "pcl-name", say: "The name of the fabric has up to 64 characters." };
    if (needsWkid && !/^\s*\d{3,6}\s*$/.test(draft.wkid)) return { at: "pcl-wkid", say: "Give the coordinate system as a number, such as 5254." };
    if (!draft.types.length) return { at: "pclAddType", say: "Add at least one parcel type." };
    const seen = new Set(), taken = new Set();
    for (const [i, t] of draft.types.entries()) {
      const name = t.name.trim(), key = name.toLowerCase();
      if (!name) return { at: `pcl-type-${i}-name`, say: "Give the parcel type a name." };
      if (name.length > 40) return { at: `pcl-type-${i}-name`, say: "Every parcel type has a name of 1 to 40 characters." };
      if (seen.has(key)) return { at: `pcl-type-${i}-name`, say: "Another parcel type has this name." };
      seen.add(key);
      if (t.polygonLayerId !== null && taken.has(t.polygonLayerId)) return { at: `pcl-type-${i}-layer`, say: "Another parcel type uses this layer." };
      if (t.polygonLayerId !== null) taken.add(t.polygonLayerId);
    }
    return null;
  }

  /** What is sent of a set-up. */
  const pclSend = (draft, needsWkid) => ({ name: draft.name.trim(), ...(needsWkid ? { wkid: Number(draft.wkid) } : {}),
    types: draft.types.map(t => ({ name: t.name.trim(), administrative: t.administrative, strata: t.strata, polygonLayerId: t.polygonLayerId ?? null, lineLayerId: t.lineLayerId ?? null })) });

  /** The parcel types that a set-up leaves out, by name. */
  const pclGone = (definition, draft) => pclList(definition?.types).filter(t => !draft.types.some(d => d.polygonLayerId === t.polygonLayerId)).map(t => t.name);

  /** How much of a load is done, from 0 to 1, or null while that is not known. Copying is the first tenth, building the rest. */
  function pclPart(load) {
    if (!load || !(load.total > 0) || load.status === "undoing") return null;
    const part = Math.min(1, load.done / load.total);
    return load.status === "copying" ? part * 0.1 : 0.1 + part * 0.9;
  }

  /** The state of a fabric in a word. */
  const pclState = s => (s.dirty > 0 ? "Has edits to validate" : s.errors > 0 ? "Has errors" : "Validated");

  const pure = { pclRead, pclDraft, pclWrong, pclSend, pclGone, pclPart, pclState, pclRuns };
  if (typeof module !== "undefined" && module.exports) { module.exports = pure; return; }

  // --------------------------------------------------------------------------------------------------- words and requests

  const $ = id => document.getElementById(id);
  /** The units of area that plans state, and the others that ArcGIS has a code for. An array: an object would sort the codes. */
  const PCL_UNITS = [
    [109404, "Square metres"], [109401, "Hectares"], [109463, "Ares"], [109414, "Square kilometres"], [109405, "Square feet"],
    [109406, "Square feet (US survey)"], [109402, "Acres"], [109403, "Acres (US survey)"], [109442, "Square yards"], [109439, "Square miles"],
  ];
  const PCL_OTHER_UNITS = [
    [109443, "Square yards (US survey)"], [109413, "Square miles (US survey)"], [109453, "Square inches"], [109454, "Square inches (US survey)"],
    [109455, "Square rods"], [109456, "Square rods (US survey)"], [109444, "Square chains"], [109411, "Square chains (US survey)"],
    [109445, "Square links"], [109412, "Square links (US survey)"], [109408, "Square fathoms"], [109409, "Square nautical miles"],
    [109457, "Square nautical miles (US)"], [109458, "Square nautical miles (UK)"], [109410, "Square metres (German legal)"],
    [109450, "Square decimetres"], [109451, "Square centimetres"], [109452, "Square millimetres"], [109465, "Square micrometres"],
    [109466, "Square nanometres"], [109460, "Squares of 50 km"], [109461, "Squares of 150 km"], [109462, "Square varas (Texas)"],
    [109407, "Square feet (Clarke)"], [109415, "Square yards (Clarke)"], [109416, "Square chains (Clarke)"], [109417, "Square links (Clarke)"],
    [109419, "Square feet (Sears)"], [109418, "Square yards (Sears)"], [109420, "Square chains (Sears)"], [109421, "Square links (Sears)"],
    [109447, "Square feet (Sears 1922, truncated)"], [109446, "Square yards (Sears 1922, truncated)"],
    [109448, "Square chains (Sears 1922, truncated)"], [109449, "Square links (Sears 1922, truncated)"], [109423, "Square feet (Benoit A)"],
    [109422, "Square yards (Benoit A)"], [109424, "Square chains (Benoit A)"], [109425, "Square links (Benoit A)"],
    [109427, "Square feet (Benoit B)"], [109426, "Square yards (Benoit B)"], [109428, "Square chains (Benoit B)"],
    [109429, "Square links (Benoit B)"], [109430, "Square feet (British 1865)"], [109441, "Square feet (British 1936)"],
    [109431, "Square feet (Indian)"], [109432, "Square feet (Indian 1937)"], [109433, "Square feet (Indian 1962)"],
    [109434, "Square feet (Indian 1975)"], [109435, "Square yards (Indian)"], [109436, "Square yards (Indian 1937)"],
    [109437, "Square yards (Indian 1962)"], [109438, "Square yards (Indian 1975)"], [109440, "Square feet (Gold Coast)"], [109459, "Square smoots"],
    [109464, "Square DTP points"],
  ];
  /** Web Mercator, by each number it goes by: an area measured in it is wrong away from the equator. */
  const PCL_MERCATOR = new Set([3857, 102100, 102113, 900913, 3785]);
  const PCL_MERCATOR_SAYS = "Areas and lengths measured in Web Mercator are wrong, and more so the farther a place is from the equator. A national grid, a state plane or a UTM zone measures them right.";
  /** A rule whose words, as ArcGIS puts them, say little to somebody who does not know the trade. */
  const PCL_RULES = { "Boundary lines must not have dangles.": "Boundary lines must not have loose ends." };
  const PCL_LAYER = 500000, PCL_PAGE = 25;

  /** The server's sentences this page shows, so that each has its translation. */
  const PCL_SAID = [
    "A view has no parcel fabric of its own. Set it up on the service the view shows.",
    "A parcel fabric is kept in a hosted feature service. This one shows registered data.",
    "This service has a network. A parcel fabric is set up in a service of its own.",
    "This service has a parcel fabric. A network is set up in a service of its own.",
    "The fabric's own layers are added to the service, which its versions do not allow. Turn versions off, set up the fabric, and turn them on again.",
    "Parcels are being loaded into it. Stop that first.",
    "Parcels are being loaded into this fabric already.",
    "Parcels are measured in a plane, and {0} is in degrees. Use a projected coordinate system for the area, such as a national grid, a state plane or a UTM zone.",
    "The parcel type '{0}' names layer {1}. {2}",
    "'{0}' keeps heights or measures, and the layers of a fabric here are flat. Copy it into a new parcel type instead.",
    "'{0}' has a field called '{1}' of another type than the fabric needs. Rename it, or copy the layer into a new parcel type instead.",
    "'{0}' is not a field of numbers.",
    "The server does not know the coordinate system {0}. Check the number.",
    "The server could not finish it. The reason is in its log.",
    "There are no polygons to make parcels of.",
    "Lines must be covered by boundary.", "Points must be disjoint.", "Parcels must not overlap.", "Boundary must be covered by lines.",
    "Boundary must not self-overlap.", "Boundary lines must not self-intersect.", "Boundary lines must be covered by point.",
  ];

  const pclPath = s => (s.folder ? `${encodeURIComponent(s.folder)}/` : "") + encodeURIComponent(s.name);
  const pclUrl = (s, face) => `/rest/services/${pclPath(s)}/${face}`;
  const pclAdmin = (s, more = "") => `/admin/services/${encodeURIComponent(s.name)}/parcels${more}?folder=${encodeURIComponent(s.folder)}`;
  const pclService = s => (s.folder ? `${s.folder}/${s.name}` : s.name);
  const pclWord = say => (typeof root.GraticulaI18n?.translate === "function" && root.GraticulaI18n.translate(say)) || say;

  /** A request whose failure is a sentence, also when there was no answer at all. */
  async function pclApi(url, options) {
    try { return await api(url, options); } catch (e) {
      if (!e.status && e instanceof TypeError) throw new Error("The server could not be reached. Try again.");
      throw e;
    }
  }

  async function pclAsk(url, form) {
    const answer = await pclApi(url, form && { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: new URLSearchParams({ ...form, f: "json" }) });
    if (answer?.error) throw new Error(answer.error.message || "The server refused it.");
    return answer;
  }

  const pclPost = (url, body) => pclApi(url, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const pclCount = async (s, layer, where) => (await pclAsk(`${pclUrl(s, "FeatureServer")}/${layer}/query`, { where, returnCountOnly: "true" })).count || 0;

  let pclSaying = 0;
  /** A line in a live region that is already on the page, emptied first so the same sentence twice is said twice. */
  /** What was said last, before it is on the page. */
  let pclLast = "";

  function pclSay(message, bad = false) {
    pclLast = message;
    const line = $("pclSays");
    clearTimeout(pclSaying);
    if (!line) return;
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) pclSaying = setTimeout(() => { if ($("pclSays") === line) line.textContent = message; }, 30);
  }

  // ------------------------------------------------------------------------------------------------ the block in Settings

  const pclOf = doc => doc?.controllerDatasetLayers?.parcelLayerId ?? null;

  let pclAt = null;
  function pclItem() {
    if (typeof serviceItem !== "undefined" && serviceItem) return serviceItem;
    return pclAt && { bare: pclAt.name, folder: pclAt.folder || "", title: pclAt.name };
  }

  function pclDraw(box, at) {
    if (!box) return;
    pclAt = at;
    box.innerHTML = `
      <h4 id="pclHead">Parcels</h4>
      <div class="setting"><span class="q">Status:</span>
        <span class="val" id="pclState">reading…</span>
        <span><button type="button" class="tiny" data-pcl-open aria-describedby="pclState" hidden>Set up parcels</button></span></div>
      <p class="hint">A parcel fabric keeps parcels together with their boundary lines, their corner points and the plan or deed that made each of
        them, and checks that they fit together. In ArcGIS Pro, its parcel tools draw, divide, merge and adjust them.</p>`;
    pclReadState();
  }

  async function pclReadState() {
    const item = pclItem();
    if (!item) return;
    try {
      const doc = await pclAsk(`${pclUrl({ name: item.bare, folder: item.folder || "" }, "FeatureServer")}?f=json`);
      const line = $("pclState"), there = pclOf(doc) !== null;
      if (typeof serviceDoc !== "undefined" && serviceDoc) serviceDoc.controllerDatasetLayers = doc.controllerDatasetLayers;
      pclFact(there);
      if (!line) return;
      line.textContent = there ? "Parcel fabric" : "No parcel fabric";
      const button = document.querySelector("#pclBox [data-pcl-open]");
      button.textContent = there ? "Open parcels" : "Set up parcels";
      button.hidden = false;
      if (Date.now() < pclRefocus && document.activeElement === document.body) button.focus();
    } catch (e) {
      if ($("pclState")) $("pclState").textContent = `Could not be read: ${e.message || e}`;
    }
  }

  /** The row among the service's facts, which has to follow the set-up without the page being drawn again. */
  function pclFact(on) {
    const list = $("svcFacts"), there = list?.querySelector("dd:has(> [data-pcl-open])");
    if (on && list && !there) list.insertAdjacentHTML("beforeend", `<dt>Parcel fabric</dt><dd><button type="button" class="linkbtn" data-pcl-open>Open parcels</button></dd>`);
    else if (!on && there) { there.previousElementSibling?.remove(); there.remove(); }
  }

  // ------------------------------------------------------------------------------------------------------- the dialog

  /** What the dialog shows: the service, its fabric, and the page it is on. */
  let pcl = null;
  let pclReturn = null;
  /** Until when the way in takes the focus as the page is drawn again, which happens more than once. */
  let pclRefocus = 0;
  /** What is under way, by service, with the sentence that says so. It goes on when the dialog is closed. */
  const pclWorks = new Map();
  /** The loads that are watched, by service. They are watched until they end, also when the dialog is closed. */
  const pclWatched = new Map();
  const pclKey = s => `${s.folder}/${s.name}`;
  const pclGoing = () => (pcl ? pclWorks.get(pclKey(pcl)) : undefined);
  const pclWork = () => pclGoing()?.saying;

  function pclMark() {
    const busy = !!pclWork();
    for (const b of $("pclDialog").querySelectorAll("[data-pcl-act]")) if (busy) b.setAttribute("aria-disabled", "true"); else b.removeAttribute("aria-disabled");
  }

  async function pclOpen(from) {
    const item = pclItem();
    if (!item) return;
    pclReturn = from;
    pcl = { name: item.bare, folder: item.folder || "", title: item.title || item.bare, manages: item.manages !== false && !item.isView, touched: false, page: "main" };
    $("pclTitle").textContent = "Parcels";
    $("pclBody").innerHTML = `<p class="hint">Loading the parcels…</p>`;
    $("pclFoot").innerHTML = `<p class="hint fill" id="pclSays" role="status" aria-live="polite"></p><span id="pclActions"></span>`;
    if (!$("pclDialog").open) $("pclDialog").showModal();
    $("pclTitle").focus();
    await pclMain();
  }

  /** Says something of a service whose dialog is closed. The sentence is translated by itself: behind a name it would be read as another. */
  function pclTell(state, say, ok) {
    const all = `${state.title}: ${pclWord(say)}`;
    toast(all, ok);
    if (pcl && $("pclDialog")?.open && !pclWork()) pclSay(all, !ok);
  }

  /** Runs one piece of work: a second press does nothing, the pressed button keeps the focus, and a refusal is said. `over` says it is done where the dialog was closed meanwhile. */
  async function pclDo(button, saying, work, over = null) {
    if (pclWork()) return false;
    const state = pcl, key = pclKey(state);
    const here = () => pcl === state || (!!pcl && pclKey(pcl) === key && pcl.page === "main");
    pclWorks.set(key, { saying: saying || "Loading…", over });
    button?.setAttribute("aria-disabled", "true");
    pclMark();
    if (saying) pclSay(saying);
    try {
      await work(state);
      if (!here() && over) pclTell(state, over, true);
      return here();
    } catch (e) {
      // A refusal may belong to a field of the page that asked, while that page is still the one shown.
      if (e.pclField && pcl === state && $(e.pclField)) pclFault(e.pclField, e.message);
      else if (here()) pclSay(e.message || String(e), true);
      else if (saying) pclTell(state, String(e.message || e), false);
      return false;
    } finally {
      pclWorks.delete(key);
      // A dialog opened again meanwhile repeats what was being done; it is done now.
      if (saying && pcl && pclKey(pcl) === key && pclLast === saying) pclSay("");
      button?.removeAttribute("aria-disabled");
      pclMark();
      if (!pcl) pclReadState();
    }
  }

  /**
   * The main page. What is said may be a function of what was read; `focus` is the id of a control, or several of which the first that is there gets it.
   * Reading takes a moment: when somebody went to another page meanwhile, or it was read again, this reading draws nothing.
   */
  async function pclMain(say = "", focus = null, bad = false) {
    const state = pcl, turn = state.turn = (state.turn || 0) + 1;
    const late = () => pcl !== state || state.turn !== turn || state.page !== "main";
    /** Drops this reading. What it had to say is said all the same, where only the page changed. */
    const drop = () => {
      if (pcl !== state || state.turn !== turn || !say) return;
      const is = typeof say === "function" ? (numbers ? say(state) : null) : { say, bad };
      if (is?.say) pclTell(state, is.say, !is.bad);
    };
    let numbers = false;
    state.page = "main";
    state.touched = false;
    state.draft = null;
    try {
      const doc = await pclAsk(`${pclUrl(state, "FeatureServer")}?f=json`);
      state.on = pclOf(doc) !== null;
      state.setup = state.manages ? await pclAsk(pclAdmin(state)) : null;
      if (state.on) {
        const [layer, face] = await Promise.all([pclAsk(`${pclUrl(state, "FeatureServer")}/${PCL_LAYER}?f=json`), pclAsk(`${pclUrl(state, "ParcelFabricServer")}?f=json`)]);
        state.fabric = pclRead(layer);
        state.edits = face.userMayEdit === true;
        state.shown = PCL_PAGE;
        await pclNumbers(state);
        numbers = true;
      }
      if (late()) { drop(); return; }
      if (state.on) pclDrawFabric(); else pclDrawNone();
    } catch (e) {
      if (late()) { drop(); return; }
      $("pclTitle").textContent = "Parcels";
      $("pclBody").innerHTML = `<p>The parcels could not be read.</p>`;
      $("pclActions").innerHTML = `<button type="button" id="pclAgain">Try again</button>`;
      pclSay(e.message || String(e), true);
      $("pclAgain").focus();
      return;
    }
    if (pclRuns(state.setup?.load)) pclWatch(state);
    const going = pclWork();
    if (going) { pclMark(); if (!say) say = going; }
    if (typeof say === "function") ({ say, focus = focus, bad = false } = say(state));
    pclSay(say, bad);
    ([].concat(focus || []).map($).find(Boolean) || $("pclTitle")).focus();
  }

  const PCL_CURRENT = "isretired IS NULL OR isretired <> 1", PCL_ERROR = "isexception IS NULL OR isexception <> 1";
  const pclErrorLayers = s => [s.fabric.system.pointErrorsLayerId, s.fabric.system.lineErrorsLayerId, s.fabric.system.polygonErrorsLayerId].filter(Number.isInteger);

  /** Up to `most` rows of the three layers of errors, one layer after another. */
  async function pclErrorRows(state, where, most) {
    const rows = [];
    for (const layer of pclErrorLayers(state)) {
      for (let at = 0; rows.length < most;) {
        const got = await pclAsk(`${pclUrl(state, "FeatureServer")}/${layer}/query`, { where, outFields: "*", returnGeometry: "false", orderByFields: "objectid", resultOffset: String(at), resultRecordCount: String(most - rows.length) });
        const all = pclList(got.features);
        rows.push(...all.map(f => ({ layer, ...f.attributes })));
        at += all.length;
        if (!all.length || !got.exceededTransferLimit) break;
      }
    }
    return rows;
  }

  async function pclNumbers(state) {
    const sum = async where => (await Promise.all(pclErrorLayers(state).map(l => pclCount(state, l, where)))).reduce((a, b) => a + b, 0);
    [state.dirty, state.errors, state.allowed] = await Promise.all([pclCount(state, state.fabric.system.dirtyAreasLayerId, "1=1"), sum(PCL_ERROR), sum("isexception = 1")]);
    await Promise.all(state.fabric.types.map(async t => { [t.now, t.past] = await Promise.all([pclCount(state, t.polygons, PCL_CURRENT), pclCount(state, t.polygons, "isretired = 1")]); }));
    [state.errorRows, state.allowedRows] = await Promise.all([pclErrorRows(state, PCL_ERROR, state.shown), pclErrorRows(state, "isexception = 1", state.shown)]);
  }

  const pclLoose = (state, layer) => state.setup?.counts?.[layer]?.withoutRecord || 0;
  const pclDegrees = state => state.setup?.unit?.name === "degrees";

  function pclDrawNone() {
    const s = pcl, refused = s.setup?.refusal || (pclDegrees(s) ? "This service is in degrees, and parcels are measured in a plane. Set them up in a service with a projected coordinate system." : "");
    $("pclTitle").textContent = "Parcels";
    $("pclBody").innerHTML = `<p>This service has no parcel fabric.</p>
      ${!s.manages ? `<p class="hint">Its owner or an administrator can set one up.</p>` : refused ? `<p class="untwarn">${h(refused)}</p>` : `
      <p class="hint">Say which types of parcels you keep, such as lots and roads. For each type, the server adds a layer of polygons, or uses one that is there, and a layer of boundary lines. It also adds layers for corner points, records and errors.</p>
      <p class="hint">Then make parcels of polygons that you have already.</p>`}`;
    $("pclActions").innerHTML = s.manages && !refused ? `<button type="button" class="primary" id="pclSetUp" data-pcl-act>Set up</button>` : "";
  }

  function pclDrawFabric() {
    const s = pcl, total = s.fabric.types.reduce((n, t) => n + t.now, 0), loading = pclRuns(s.setup?.load), last = s.setup?.load;
    const loose = s.fabric.types.reduce((n, t) => n + pclLoose(s, t.polygons), 0);
    $("pclTitle").innerHTML = `<bdi translate="no">${h(s.fabric.name || s.title)}</bdi>`;
    const say = loading ? "" : s.dirty > 0 ? s.edits ? "Validate finds overlaps, boundaries without lines and missing corners where something was edited. It does not look for gaps between parcels." : ""
      : s.errors > 0 ? s.edits ? "Correct the features below in ArcGIS Pro, then validate again. An error that is right as it is can be made an exception." : "" : "";
    $("pclBody").innerHTML = `
      <div id="pclLoading"></div>
      ${!loading && last?.status === "failed" && last.message ? `<div class="untwarn" id="pclFailed"><p><b>The last load failed.</b>${last.endedAt ? ` <span class="untcount" translate="no">${h(new Date(last.endedAt).toLocaleString())}</span>` : ""}<br><span>${h(last.message)}</span></p>
        <div class="row"><button type="button" class="tiny" id="pclDismiss" data-pcl-act>Dismiss<span class="sr-only"> the message about the last load</span></button></div></div>` : ""}
      <dl class="untfacts"><div><dt>State</dt><dd id="pclStateNow">${loading ? "Parcels are being added" : pclState(s)}</dd></div>
        ${s.fabric.types.length === 1 ? `<div><dt>Current parcels</dt><dd>${num(total)}</dd></div>` : ""}
        <div><dt>Edits to validate (dirty areas)</dt><dd>${num(s.dirty)}</dd></div><div><dt>Errors</dt><dd>${num(s.errors)}</dd></div>
        ${s.allowed ? `<div><dt>Exceptions</dt><dd>${num(s.allowed)}</dd></div>` : ""}</dl>
      ${say ? `<p class="hint">${say}</p>` : ""}
      <div class="row">${s.edits && !loading ? `<button type="button" id="pclValidate" data-pcl-act>Validate</button>` : ""}
        <a class="btn" href="webmap.html?service=${encodeURIComponent(pclService(s))}" target="_blank" rel="noopener">Open in Map Viewer<span class="sr-only"> (new tab)</span></a></div>
      ${!s.edits ? `<p class="hint">You can view the parcels. To validate them, you need edit access to the service.</p>` : ""}
      <table><caption><b>Parcel types</b></caption>
        <thead><tr><th scope="col">Type</th><th scope="col">Current</th><th scope="col">Historic</th>${loose ? `<th scope="col">Without a record</th>` : ""}</tr></thead>
        <tbody>${s.fabric.types.map(t => `<tr><th scope="row"><bdi translate="no">${h(t.name)}</bdi>${t.administrative ? ` <span class="untcount">covers other parcels</span>` : ""}${t.strata ? ` <span class="untcount">stacked by floor</span>` : ""}</th>
          <td><span class="untlabel" aria-hidden="true">Current:</span> ${num(t.now)}</td><td><span class="untlabel" aria-hidden="true">Historic:</span> ${num(t.past)}</td>${loose ? `<td><span class="untlabel" aria-hidden="true">Without a record:</span> ${num(pclLoose(s, t.polygons))}</td>` : ""}</tr>`).join("")}</tbody></table>
      ${loose ? `<p class="hint">A polygon without a record has no boundary lines or corner points yet. Add parcels makes them.</p>` : ""}
      ${s.errors ? `<h4 id="pclErrorsHead" tabindex="-1">Errors</h4><ul class="untlist" id="pclErrors">${pclDrawErrors(s.errorRows, s.errors, false)}</ul>` : ""}
      ${s.allowed ? `<h4 id="pclAllowedHead" tabindex="-1">Exceptions</h4><ul class="untlist" id="pclAllowed">${pclDrawErrors(s.allowedRows, s.allowed, true)}</ul>` : ""}
      ${s.setup && !loading ? `<h4>Set-up</h4><div class="row"><button type="button" id="pclChange" data-pcl-act>Change the parcel types</button>
        <button type="button" class="danger" id="pclRemove" data-pcl-act>Remove the parcel fabric</button></div>` : ""}`;
    $("pclActions").innerHTML = s.setup && !loading ? `<button type="button" class="${total ? "" : "primary"}" id="pclAdd" data-pcl-act>Add parcels</button>` : "";
    if (loading) pclDrawLoad(last);
  }

  function pclDrawErrors(rows, all, allowed) {
    const s = pcl, shapes = new Set(s.fabric.types.flatMap(t => [t.polygons, t.lines]).concat([s.fabric.system.pointsLayerId, s.fabric.system.connectionsLayerId]));
    return rows.map((e, i) => {
      const id = `pcl${allowed ? "A" : "E"}${i}`, one = Number.isInteger(e.originobjectid);
      return `<li id="${id}" tabindex="-1"><span><b><bdi translate="no">${h(e.originobjectclassname || String(e.origin))}</bdi></b> ${one ? `<span>Object ID ${h(String(e.originobjectid))}</span>` : ""}${one && Number.isInteger(e.destinationobjectid) && e.destinationobjectid > 0 ? ` <span>with object ID ${h(String(e.destinationobjectid))}</span>` : ""}<br><span>${h(PCL_RULES[e.ruledescription] || e.ruledescription || "")}</span></span>
        <span class="pclacts">${one && shapes.has(e.origin) ? `<a href="webmap.html?service=${encodeURIComponent(pclService(s))}&feature=${e.origin},${e.originobjectid}" target="_blank" rel="noopener" aria-describedby="${id}">Show on the map<span class="sr-only"> (new tab)</span></a>` : ""}
        ${s.edits ? `<button type="button" class="tiny" data-pcl-except="${i}" data-on="${allowed ? 0 : 1}" data-pcl-act aria-describedby="${id}">${allowed ? "Not an exception" : "Make an exception"}</button>` : ""}</span></li>`;
    }).join("") + (all > rows.length ? `<li><button type="button" class="tiny" data-pcl-more="${allowed ? "A" : "E"}">Show more</button></li>` : "");
  }

  async function pclMore(kind) {
    const state = pcl, first = state.shown;
    state.shown += PCL_PAGE;
    if (await pclDo(null, "", () => pclNumbers(state)) && pcl === state && state.page === "main") { pclDrawFabric(); $(`pcl${kind}${first}`)?.focus(); }
  }

  async function pclExcept(button) {
    const state = pcl, on = button.dataset.on === "1", row = (on ? state.errorRows : state.allowedRows)[Number(button.dataset.pclExcept)];
    const done = await pclDo(button, on ? "Making it an exception…" : "Making it an error again…", async at => {
      const got = await pclAsk(`${pclUrl(at, "FeatureServer")}/${row.layer}/updateFeatures`, { features: JSON.stringify([{ attributes: { objectid: row.objectid, isexception: on ? 1 : 0 } }]) });
      const bad = pclList(got.updateResults).find(r => !r.success);
      if (bad) throw new Error(bad.error?.description || bad.error?.message || "The server refused it.");
    });
    if (done) await pclMain(on ? "It is an exception now, and is not counted as an error." : "It is an error again.", on ? ["pclErrorsHead", "pclAllowedHead"] : ["pclAllowedHead", "pclErrorsHead"]);
  }

  /** What a validation found, as the state says it. */
  const pclAfter = s => ({ say: s.errors > 0 && s.page !== "main" && !(s.dirty > 0) ? (s.errors === 1 ? "Validated. There is 1 error." : `Validated. There are ${num(s.errors)} errors.`) : s.dirty > 0 ? "Something was edited meanwhile. Validate again." : s.errors === 0 ? "Validated. The checks found no errors." : s.errors === 1 ? "Validated. There is 1 error: it is listed here." : `Validated. There are ${num(s.errors)} errors: they are listed here.`,
    focus: s.errors ? "pclErrorsHead" : "pclValidate" });

  async function pclValidate(button) {
    if (await pclDo(button, "Validating the parcels…", at => pclAsk(`${pclUrl(at, "ValidationServer")}/evaluate`, { evaluationType: `["topologyRules"]` }), "The parcels are validated.")) await pclMain(pclAfter);
  }

  async function pclRemove(button) {
    const state = pcl;
    if (!await askServerConfirm({ title: "Remove the parcel fabric?", body: "ArcGIS Pro's parcel tools no longer work with this service. Every layer and feature stays. To use them in a new fabric here, give the parcel types the same names.", action: "Remove parcel fabric" }) || pcl !== state) return;
    if (await pclDo(button, "Removing the parcel fabric…", at => pclApi(pclAdmin(at), { method: "DELETE" }), "The parcel fabric was removed.")) { pclReadState(); await pclMain("The parcel fabric was removed.", "pclSetUp"); }
  }

  // ------------------------------------------------------------------------------------------------------- the set-up

  const pclOptions = (all, value) => all.map(([v, word, own]) => `<option value="${h(String(v))}"${String(v) === String(value ?? "") ? " selected" : ""}${own ? ` translate="no"` : ""}>${h(word)}</option>`).join("");
  const pclField = (id, label, control, hint = "") => `<div class="stacked"><label for="${id}">${label}</label>${control}${hint ? `<span class="hint" id="${id}-hint">${hint}</span>` : ""}</div>`;
  const pclNeedsWkid = s => !s.setup.definition && !Number.isInteger(s.setup.srid);

  function pclSetUp() {
    const s = pcl;
    s.page = "setup";
    s.touched = false;
    s.draft = pclDraft(s.setup.definition, s.title, pclList(s.setup.polygonLayers));
    pclSay("");
    pclDrawSetup();
    $("pclBody").scrollTop = 0;
    $("pclTitle").focus();
  }

  function pclDrawSetup(focus = null) {
    const s = pcl, d = s.draft, free = pclList(s.setup.polygonLayers), top = $("pclBody").scrollTop;
    $("pclTitle").textContent = s.setup.definition ? "Change the parcel types" : "Set up parcels";
    $("pclBody").innerHTML = `
      ${pclField("pcl-name", "Name", `<input type="text" id="pcl-name" maxlength="64" autocomplete="off" value="${h(d.name)}">`)}
      ${pclNeedsWkid(s) ? pclField("pcl-wkid", "Coordinate system", `<input type="text" inputmode="numeric" id="pcl-wkid" autocomplete="off" aria-describedby="pcl-wkid-hint" value="${h(d.wkid)}">`,
        "The number (WKID) of a projected coordinate system, such as 5254 for TUREF / TM30. It cannot be changed later.") : ""}
      <p class="untwarn" id="pclMercator"${PCL_MERCATOR.has(pclNeedsWkid(s) ? Number(d.wkid) : s.setup.definition ? 0 : s.setup.srid) ? "" : " hidden"}>${PCL_MERCATOR_SAYS}</p>
      <h4 id="pclTypesHead" tabindex="-1">Parcel types</h4>
      ${d.types.map((t, i) => pclDrawType(t, i, free, d.types.length)).join("")}
      <div class="row"><button type="button" id="pclAddType">Add a parcel type</button></div>`;
    $("pclActions").innerHTML = `<button type="button" class="ghost" id="pclBack" data-pcl-act>Back</button> <button type="button" class="primary" id="pclSave" data-pcl-act>${s.setup.definition ? "Save" : "Set up parcels"}</button>`;
    $("pclBody").scrollTop = top;
    if (focus) $(focus)?.focus();
  }

  function pclDrawType(t, i, free, many) {
    const at = `pcl-type-${i}`;
    return `<fieldset><legend>${t.name.trim() ? `<bdi translate="no">${h(t.name)}</bdi>` : "New parcel type"}</legend>
      ${pclField(`${at}-name`, "Name of the type", `<input type="text" id="${at}-name" maxlength="40" autocomplete="off" aria-describedby="${at}-name-hint" value="${h(t.name)}">`, "For example Lot, Road or District.")}
      ${t.there || !free.length ? "" : pclField(`${at}-layer`, "Polygons", `<select id="${at}-layer" aria-describedby="${at}-layer-hint">${pclOptions([["", "A new layer"], ...free.map(l => [l.id, l.name, true])], t.polygonLayerId)}</select>`,
        "A layer that is used keeps its features and fields, and gets the fields of a parcel.")}
      <label class="check"><input type="checkbox" id="${at}-administrative"${t.administrative ? " checked" : ""}> <span>These parcels cover others<br><span class="hint">Districts and sections do. The parcels below them stay as they are.</span></span></label>
      <label class="check"><input type="checkbox" id="${at}-strata"${t.strata ? " checked" : ""}> <span>These parcels lie above each other<br><span class="hint">Units of a building do. Each parcel then says which floor it is on.</span></span></label>
      ${many > 1 ? `<div class="row"><button type="button" class="tiny ghost" data-pcl-drop="${i}">Remove this type<span class="sr-only"> <bdi translate="no">${h(t.name)}</bdi></span></button></div>` : ""}</fieldset>`;
  }

  /** Takes what the form holds into the set-up. */
  function pclTake() {
    const d = pcl.draft;
    d.name = $("pcl-name").value;
    if ($("pcl-wkid")) d.wkid = $("pcl-wkid").value;
    for (const [i, t] of d.types.entries()) {
      const at = `pcl-type-${i}`, layer = $(`${at}-layer`);
      t.name = $(`${at}-name`).value;
      if (layer) t.polygonLayerId = layer.value === "" ? null : Number(layer.value);
      t.administrative = $(`${at}-administrative`).checked;
      t.strata = $(`${at}-strata`).checked;
    }
    return d;
  }

  function pclFault(at, say) {
    const field = $(at);
    if (field && /INPUT|SELECT/.test(field.tagName)) { field.setAttribute("aria-invalid", "true"); field.setAttribute("aria-describedby", `${(field.getAttribute("aria-describedby") || "").replace(/\s*pclSays/, "")} pclSays`.trim()); }
    field?.focus();
    pclSay(say, true);
  }

  async function pclSave(button) {
    const state = pcl, d = pclTake(), before = !!state.setup.definition, needs = pclNeedsWkid(state), wrong = pclWrong(d, needs);
    if (wrong) { pclFault(wrong.at, wrong.say); return; }
    if (needs && PCL_MERCATOR.has(Number(d.wkid)) && (!await askServerConfirm({ title: "Set up parcels in Web Mercator?", body: PCL_MERCATOR_SAYS, action: "Set up all the same", danger: false }) || pcl !== state)) {
      if (pcl === state) $("pcl-wkid")?.focus();
      return;
    }
    const gone = pclGone(state.setup.definition, d);
    if (gone.length && (!await askServerConfirm({ title: "Save with fewer parcel types?", body: `Types that leave the fabric: ${gone.join(", ")}. Their layers and features stay in the service, and are no longer parcels.`, action: "Save" }) || pcl !== state)) return;
    if (!await pclDo(button, before ? "Saving the parcel types…" : "Setting up the parcels…", async at => {
      // A refusal about the coordinate system belongs to its field.
      try { await pclPost(pclAdmin(at), pclSend(d, needs)); } catch (e) { if (needs && /coordinate system/.test(e.message || "")) e.pclField = "pcl-wkid"; throw e; }
    }, before ? "The parcel types are saved." : "The parcel fabric is set up.")) return;
    if (pcl) pcl.made = true;
    pclReadState();
    await pclMain(before ? "The parcel types are saved." : "The parcel fabric is set up. Add parcels to it.", before ? "pclChange" : "pclAdd");
  }

  // ------------------------------------------------------------------------------------------------------- adding parcels

  async function pclAdd(button) {
    const state = pcl;
    let layers = [];
    if (!await pclDo(button, "Loading your layers…", async at => {
      const own = new Set([...Object.values(at.fabric.system), ...at.fabric.types.flatMap(t => [t.polygons, t.lines])]);
      layers = pclList((await pclApi("/admin/layers?mine=true")).layers).filter(l => l.service && /Polygon/.test(l.geometryType || "") && !l.keptByServer && !(l.service === at.name && (l.folder || "") === at.folder && own.has(l.layerIndex)))
        .map(l => ({ from: l.folder ? `${l.folder}/${l.service}` : l.service, layer: l.layerIndex, name: l.title || l.name }))
        .sort((a, b) => a.name.localeCompare(b.name) || a.from.localeCompare(b.from));
    }) || pcl !== state) return;
    state.page = "add";
    state.layers = layers;
    const first = state.fabric.types.find(t => pclLoose(state, t.polygons)) || state.fabric.types[0];
    state.add = { type: first.polygons, source: pclLoose(state, first.polygons) ? "own" : "", fields: null };
    pclSay("");
    $("pclTitle").textContent = "Add parcels";
    $("pclBody").innerHTML = `
      <p class="hint">The server makes a parcel of every polygon, with its boundary lines and corner points. Lines and corners that neighbours share are made once.</p>
      ${pclField("pcl-into", "Parcel type", `<select id="pcl-into">${pclOptions(state.fabric.types.map(t => [t.polygons, t.name, true]), first.polygons)}</select>`)}
      <div class="stacked"><label for="pcl-from">Polygons</label><select id="pcl-from" aria-describedby="pcl-from-hint"></select><span class="hint" id="pcl-from-hint"></span></div>
      <div id="pclFields"></div>
      ${pclField("pcl-record", "Name of the record", `<input type="text" id="pcl-record" maxlength="255" autocomplete="off" aria-describedby="pcl-record-hint">`, "A record is the plan or deed that made the parcels, such as Plan 1.")}`;
    pclDrawFrom();
    $("pclActions").innerHTML = `<button type="button" class="ghost" id="pclBack" data-pcl-act>Back</button> <button type="button" class="primary" id="pclStart" data-pcl-act>Add parcels</button>`;
    $("pclBody").scrollTop = 0;
    $("pclTitle").focus();
  }

  /** The polygons that can be taken: those of the type that no record made, and every other polygon layer. */
  function pclDrawFrom() {
    const s = pcl, loose = pclLoose(s, s.add.type);
    if (s.add.source === "own" && !loose) s.add.source = "";
    $("pcl-from").innerHTML = pclOptions([...(s.add.source === "" ? [["", "Choose a layer"]] : []), ...(loose ? [["own", "The polygons of this type without a record"]] : [])], s.add.source)
      + s.layers.map((l, i) => `<option value="${i}" translate="no"${s.add.source === String(i) ? " selected" : ""}>${h(`${l.name} (${l.from})`)}</option>`).join("");
    $("pcl-from-hint").textContent = s.add.source === "own" ? (loose === 1 ? "1 polygon" : `${num(loose)} polygons`) : s.layers.length || loose ? "" : "There is no other polygon layer. Add one to Content first.";
    void pclDrawFields();
  }

  /** The fields that a layer's parcels take their names and areas from. */
  async function pclDrawFields() {
    const s = pcl, add = s.add, source = add.source, l = /^\d+$/.test(source) ? s.layers[Number(source)] : null;
    if (!l) { $("pclFields").innerHTML = ""; return; }
    $("pclFields").innerHTML = `<p class="hint">Loading the fields…</p>`;
    let fields = [];
    try {
      const doc = await pclAsk(`/rest/services/${l.from.split("/").map(encodeURIComponent).join("/")}/FeatureServer/${l.layer}?f=json`);
      fields = pclList(doc.fields).filter(f => !/Geometry|GlobalID|OID/.test(f.type || ""));
      add.guess = doc.displayField;
    } catch (e) {
      if (pcl === s && s.add === add && add.source === source) {
        $("pclFields").innerHTML = `<p class="bad-inline">The fields could not be loaded.</p><div class="row"><button type="button" id="pclFieldsAgain">Try again</button></div>`;
        pclSay(e.message || String(e), true);
      }
      return;
    }
    if (pcl !== s || s.page !== "add" || s.add !== add || add.source !== source) return;
    const numbers = fields.filter(f => /Integer|Double|Single/.test(f.type));
    const guess = fields.find(f => /String/.test(f.type) && f.name === add.guess)?.name || "";
    $("pclFields").innerHTML = `
      ${pclField("pcl-nameField", "Field with the parcel's name", `<select id="pcl-nameField">${pclOptions([["", "None"], ...fields.filter(f => !/Date/.test(f.type)).map(f => [f.name, f.alias || f.name, true])], guess)}</select>`)}
      <div class="untpair">${pclField("pcl-areaField", "Field with the stated area", `<select id="pcl-areaField" aria-describedby="pcl-areaField-hint">${pclOptions([["", "None"], ...numbers.map(f => [f.name, f.alias || f.name, true])], "")}</select>`, "The area that the plan or deed states.")}
        ${pclField("pcl-areaUnit", "Unit of the stated area", `<select id="pcl-areaUnit">${pclOptions(PCL_UNITS, 109404)}
          <optgroup label="Other units">${pclOptions(PCL_OTHER_UNITS, null)}</optgroup></select>`)}</div>`;
  }

  async function pclStart(button) {
    const state = pcl, add = state.add, record = $("pcl-record").value.trim(), l = /^\d+$/.test(add.source) ? state.layers[Number(add.source)] : null;
    if (add.source === "") { pclFault("pcl-from", "Choose the polygons to make parcels of."); return; }
    if (!record) { pclFault("pcl-record", "Give the record a name."); return; }
    if (l && !$("pcl-nameField")) { if ($("pclFieldsAgain")) void pclDrawFields(); pclSay("Wait until the fields are loaded."); return; }
    let there = 0;
    if (!await pclDo(button, "Starting…", async at => { there = await pclCount(at, at.fabric.system.recordsLayerId, ["name", `'${record.replaceAll("'", "''")}'`].join(" = ")); }) || pcl !== state) return;
    pclSay("");
    if (there && (!await askServerConfirm({ title: "Make a second record with this name?", body: `There is already a record called “${record}”. The parcels would belong to another one with the same name.`, action: "Add parcels", danger: false }) || pcl !== state)) {
      if (pcl === state) { pclSay(""); $("pcl-record")?.focus(); }
      return;
    }
    const area = l && $("pcl-areaField").value;
    const body = { polygonLayerId: add.type, record, ...(l ? { from: l.from, fromLayer: l.layer, nameField: $("pcl-nameField").value || null, areaField: area || null, areaUnit: area ? Number($("pcl-areaUnit").value) : null } : {}) };
    if (await pclDo(button, "Starting…", async at => { at.setup.load = await pclPost(pclAdmin(at, "/load"), body); pclWatch(at); }, "Parcels are being added.")) await pclMain("Parcels are being added. You can close this and go on working.", "pclStop");
  }

  const PCL_STEP = { copying: "Copying the polygons", building: "Making boundary lines and corner points", undoing: "Taking back what was made" };

  /** How far a load is. Drawn once, and then only its numbers change: a button that is drawn again loses its focus. */
  function pclDrawLoad(load) {
    const box = $("pclLoading");
    if (!box) return;
    if (!$("pclBar")) {
      box.innerHTML = `<div class="untwarn"><p><b id="pclStep"></b> <span id="pclCounted"></span></p><progress id="pclBar" max="1" aria-labelledby="pclStep"></progress>
        <div class="row"><button type="button" id="pclStop">Stop</button></div></div>`;
    }
    const step = PCL_STEP[load.status], part = pclPart(load);
    if ($("pclStep").textContent !== pclWord(step)) $("pclStep").textContent = step;
    $("pclCounted").textContent = load.total > 0 && load.status !== "undoing" ? `${num(load.done)} / ${num(load.total)}` : "";
    if (part === null) $("pclBar").removeAttribute("value"); else $("pclBar").value = part;
    if (load.status === "undoing") $("pclStop").setAttribute("aria-disabled", "true");
  }

  /** Looks how far a load is until it ends, also when the dialog is closed, and says how it ended. */
  function pclWatch(at) {
    const key = pclKey(at);
    if (pclWatched.has(key)) return;
    let failures = 0, said = "";
    pclWatched.set(key, true);
    const look = async () => {
      let load = null;
      try { load = (await pclAsk(pclAdmin(at))).load; failures = 0; } catch { failures++; }
      const here = pcl && pclKey(pcl) === key && pcl.page === "main" ? pcl : null;
      if (failures > 0 && failures < 5) { setTimeout(look, 3000); return; }
      if (pclRuns(load)) {
        if (here && $("pclLoading")) { here.setup.load = load; pclDrawLoad(load); if (said && said !== load.status) pclSay(PCL_STEP[load.status]); said = load.status; }
        setTimeout(look, 1200);
        return;
      }
      pclWatched.delete(key);
      const [say, ok] = failures ? ["The server could not be reached, so it is not known how far the load is.", false]
        : load?.status === "done" ? [load.skipped > 0 ? `The parcels were added. Features without a shape were left out: ${num(load.skipped)}` : "The parcels were added.", true]
        : load?.status === "stopped" ? ["The load was stopped, and what it made was taken back.", true] : [load?.message || "The load did not finish.", false];
      if (here && !failures) await pclMain(load?.status === "done" ? s => ({ say: say, focus: s.edits ? "pclValidate" : null }) : say, "pclAdd", !ok);
      else pclTell(at, say, ok);
    };
    setTimeout(look, 600);
  }

  async function pclStop(button) {
    const state = pcl, yes = await askServerConfirm({ title: "Stop adding parcels?", body: "The parcels that this load made so far are removed again.", action: "Stop" });
    if (pcl !== state) return;
    if (!pclWatched.has(pclKey(state))) {
      // It ended while the question was open, and its button is gone.
      if (state.page !== "main") return;
      if (yes && state.setup?.load?.status === "done") pclSay("The load had already finished. Its parcels were kept.");
      (["pclValidate", "pclAdd"].map($).find(Boolean) || $("pclTitle")).focus();
      return;
    }
    if (!yes) return;
    button.setAttribute("aria-disabled", "true");
    pclSay("Stopping…");
    try { await pclApi(pclAdmin(state, "/load"), { method: "DELETE" }); } catch (e) { button.removeAttribute("aria-disabled"); pclSay(e.message || String(e), true); }
  }

  async function pclDismiss(button) {
    if (await pclDo(button, "", at => pclApi(pclAdmin(at, "/load") + "&dismiss=true", { method: "DELETE" }))) await pclMain("", ["pclAdd", "pclValidate"]);
  }

  // ------------------------------------------------------------------------------------------------------------ listening

  /** Whether what was typed may go: true at once where nothing was. */
  const pclMayLeave = async () => !pcl?.touched || await askServerConfirm({ title: "Leave without saving?", body: "What you filled in is lost.", action: "Leave" });

  async function pclBack() {
    const state = pcl, from = state.page;
    if (!await pclMayLeave() || pcl !== state) return;
    $("pclBody").innerHTML = `<p class="hint">Loading the parcels…</p>`;
    $("pclActions").innerHTML = "";
    await pclMain("", from === "add" ? "pclAdd" : state.setup.definition ? "pclChange" : "pclSetUp");
  }

  async function pclClose() {
    const state = pcl;
    if (await pclMayLeave() && pcl === state) $("pclDialog").close();
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("button") : null;
    if (!t) return;
    if (t.dataset.pclOpen !== undefined) { pclOpen(t); return; }
    if (t.id === "pclClose") { pclClose(); return; }
    if (!pcl || !t.closest("#pclDialog") || (t.getAttribute("aria-disabled") === "true" && !pclWork())) return;
    if (pclWork()) { pclSay(`${pclWord("Wait until this is over:")} ${pclWord(pclWork())}`); return; }
    if (t.dataset.pclExcept !== undefined) { pclExcept(t); return; }
    if (t.dataset.pclMore) { pclMore(t.dataset.pclMore); return; }
    if (t.dataset.pclDrop !== undefined) {
      const d = pclTake(), i = Number(t.dataset.pclDrop);
      d.types.splice(i, 1);
      pcl.touched = true;
      pclDrawSetup(`pcl-type-${Math.min(i, d.types.length - 1)}-name`);
      pclSay("The parcel type was removed.");
      return;
    }
    ({
      pclSetUp, pclChange: pclSetUp, pclSave, pclBack, pclValidate, pclRemove, pclAdd, pclStart, pclStop, pclDismiss, pclAgain: () => pclMain(), pclFieldsAgain: () => { $("pcl-from").focus(); pclSay(""); void pclDrawFields(); },
      pclAddType: () => { const d = pclTake(); d.types.push({ name: "", administrative: false, strata: false, polygonLayerId: null, lineLayerId: null }); pcl.touched = true; pclDrawSetup(`pcl-type-${d.types.length - 1}-name`); },
    })[t.id]?.(t);
  });

  document.addEventListener("change", event => {
    const t = event.target;
    if (!pcl || !(t instanceof Element) || !t.closest("#pclDialog")) return;
    pcl.touched = true;
    if (t.id === "pcl-into") { pcl.add.type = Number(t.value); pclDrawFrom(); }
    else if (t.id === "pcl-from") { pcl.add.source = t.value; $("pcl-from-hint").textContent = t.value === "own" ? (pclLoose(pcl, pcl.add.type) === 1 ? "1 polygon" : `${num(pclLoose(pcl, pcl.add.type))} polygons`) : ""; void pclDrawFields(); }
  });

  document.addEventListener("input", event => {
    const t = event.target;
    if (!pcl || !(t instanceof Element) || !t.closest("#pclDialog")) return;
    pcl.touched = true;
    if (t.id === "pcl-wkid") $("pclMercator").hidden = !PCL_MERCATOR.has(Number(t.value));
    if (!t.getAttribute("aria-invalid")) return;
    t.removeAttribute("aria-invalid");
    const left = (t.getAttribute("aria-describedby") || "").replace(/\s*pclSays/, "").trim();
    if (left) t.setAttribute("aria-describedby", left); else t.removeAttribute("aria-describedby");
    pclSay("");
  });

  document.addEventListener("DOMContentLoaded", () => {
    $("pclDialog")?.addEventListener("cancel", event => { if (pcl?.touched) { event.preventDefault(); pclClose(); } });
    $("pclDialog")?.addEventListener("close", () => {
      const going = pclGoing();
      // Only what changes something goes on; a list that was being read is of no use to a dialog that is closed.
      if (going?.over) toast(`${pcl.title}: ${pclWord(going.saying)} ${pclWord("You can go on working; it does not stop.")}`, "info");
      const made = pcl?.made;
      pcl = null;
      if (pclReturn?.isConnected) pclReturn.focus(); else document.querySelector("[data-pcl-open]")?.focus();
      pclReturn = null;
      // The page behind shows the layers there were: it is read again, and its button takes the focus when it is drawn.
      if (made && typeof serviceLayersMade === "function") { pclRefocus = Date.now() + 8000; serviceLayersMade(); }
    });
  });

  root.pclDraw = pclDraw;
  root.pclSaid = PCL_SAID;
})(typeof globalThis !== "undefined" ? globalThis : this);
