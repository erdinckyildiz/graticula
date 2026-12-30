/*
  The linear referencing system of a hosted feature service — ADR-378 §5.9. Two things in one file:

  1. Settings › Feature layer › Linear referencing: whether the service has one, and the way into it.
  2. The dialog: its networks, event layers and intersections, whether the events follow the last route edits, a place looked
     up by its measure, its set-up, and loading routes and events out of layers that are there already.

  Routes are edited in ArcGIS Pro, and by every client of `LRServer`. What this page changes goes through the same operations,
  and through the owner's set-up under `/admin/services/{name}/lrs`.

  Its own file, and every name in it starts with `lnr`: Studio's classic scripts share one namespace. It uses console.js's
  `$`, `h`, `api`, `num`, `toast`, `serviceItem`, `serviceDoc` and `askServerConfirm`.
*/
(function (root) {
  "use strict";

  const lnrList = v => (Array.isArray(v) ? v : []);

  // ------------------------------------------------------------------------------------------------------- the pure half

  /** What an event may do after each edit of its route, as ArcGIS allows it, the usual thing first. */
  const LNR_RULES = {
    Calibrate: ["StayPut", "Retire", "Move"], Retire: ["StayPut", "Retire", "Move", "Snap"], Reassign: ["StayPut", "Retire", "Move", "Snap"],
    Extend: ["StayPut", "Retire", "Move", "Cover"], Realign: ["StayPut", "Retire", "Move", "Snap", "Cover"], Reverse: ["StayPut", "Retire", "Move"],
    CartoRealign: ["HonorRouteMeasure"],
  };

  let lnrKeys = 0;
  const lnrNewNetwork = (name = "") => ({ key: ++lnrKeys, name, unit: "Meters", precision: "3", gap: "AddingEuclideanDistance", gapOffset: "0", kind: "plain", from: null, ids: "given",
    parts: [], separator: "", remeasures: false, dominance: [] });
  const lnrNewEvent = network => ({ key: ++lnrKeys, name: "", network, isLine: true, spans: false, storesRouteName: true, referentUnit: "", hasStation: false, hasDerived: false, rules: {} });
  const lnrNewMeeting = network => ({ key: ++lnrKeys, name: "", network, routeField: "routename", heightTolerance: null, with: [{ network, layerId: null, nameField: "routename", separator: " & " }] });
  const lnrNewPart = () => ({ name: "", length: 0, padding: " ", place: "None" });
  const lnrNewWin = () => ({ name: "", fields: "", event: null, greater: true, numeric: true, exceptions: "" });

  /** The set-up that is edited: what is there, or one network called Routes. Networks and layers know each other by a key, so that a new name breaks nothing. */
  function lnrDraft(definition, title) {
    if (!definition) return { name: title || "", description: "", wkid: "", hasZ: false, preventsConflicts: false, networks: [lnrNewNetwork("Routes")], events: [], intersections: [] };
    const byId = new Map(), byLayer = new Map();
    const networks = lnrList(definition.networks).map(n => {
      const one = { ...lnrNewNetwork(n.name), id: n.id, layerId: n.layerId, unit: n.unit, precision: String(n.precision), gap: n.gap, gapOffset: String(n.gapOffset ?? 0),
        kind: n.derivedFrom != null ? "derived" : n.supportsLines ? "lines" : "plain", ids: lnrList(n.routeIdFields).length ? "parts" : n.makesRouteIds ? "server" : "given",
        parts: lnrList(n.routeIdFields).map(p => ({ ...p })), separator: n.routeIdSeparator || "", remeasures: !!n.remeasuresOnCartoRealign };
      byId.set(n.id, one);
      byLayer.set(n.layerId, one);
      return one;
    });
    const events = lnrList(definition.events).map(e => {
      const one = { key: ++lnrKeys, layerId: e.layerId, name: e.name, network: byId.get(e.networkId)?.key ?? null, isLine: !!e.isLine, spans: !!e.spans, storesRouteName: !!e.storesRouteName,
        referentUnit: e.referentUnit || "", hasStation: !!e.hasStation, hasDerived: !!e.hasDerived, rules: { ...(e.rules || {}) } };
      byLayer.set(e.layerId, one);
      return one;
    });
    for (const n of lnrList(definition.networks)) {
      const one = byId.get(n.id);
      one.from = n.derivedFrom != null ? byId.get(n.derivedFrom)?.key ?? null : null;
      one.dominance = lnrList(n.dominance).map(d => ({ name: d.name, fields: lnrList(d.fields).join(", "), event: d.eventLayerId != null ? byLayer.get(d.eventLayerId)?.key ?? null : null, greater: !!d.greater,
        numeric: !!d.numeric, exceptions: lnrList(d.exceptions).join(", ") }));
    }
    const own = new Map(networks.map(n => [n.layerId, n.key]));
    return { name: definition.name || "", description: definition.description || "", wkid: "", hasZ: false, preventsConflicts: !!definition.preventsConflicts, networks, events,
      intersections: lnrList(definition.intersections).map(i => ({ key: ++lnrKeys, layerId: i.layerId, name: i.name, network: byId.get(i.networkId)?.key ?? null, routeField: i.routeField, heightTolerance: i.heightTolerance ?? null,
        with: lnrList(i.with).map(w => ({ network: own.get(w.layerId) ?? null, layerId: own.has(w.layerId) ? null : w.layerId, nameField: w.nameField || "", separator: w.separator ?? " & " })) })) };
  }

  /** The set-up that was taken down, for one that is made again on its layers: a network with routes keeps what they were measured with. */
  function lnrAgainDraft(earlier, counts, title) {
    const d = lnrDraft(earlier, title), of = o => Number(counts?.[o.layerId]) || 0;
    for (const n of d.networks) { n.kept = of(n); delete n.id; }
    for (const e of d.events) e.kept = true;
    for (const o of [...d.networks, ...d.events, ...d.intersections]) delete o.layerId;
    return d;
  }

  const lnrWords = text => String(text || "").split(",").map(s => s.trim()).filter(Boolean);
  const lnrNumber = text => { const t = String(text ?? "").trim().replace(",", "."); return t !== "" && Number.isFinite(Number(t)) ? Number(t) : null; };

  /** What is not right in a set-up: the control it is about, and the sentence. Null when it may be sent. */
  function lnrWrong(draft, needsWkid) {
    if (!draft.name.trim()) return { at: "lnr-name", say: "Give the linear referencing system a name." };
    if (needsWkid && !/^\s*\d{3,6}\s*$/.test(draft.wkid)) return { at: "lnr-wkid", say: "Give the coordinate system as a number, such as 5254." };
    if (!draft.networks.length) return { at: "lnrAddNetwork", say: "Add at least one network." };
    const seen = new Set();
    const named = (one, id, none) => {
      const name = one.name.trim(), key = name.toLowerCase();
      if (!name) return { at: id, say: none };
      if (seen.has(key)) return { at: id, say: `Two of them are called ${name}. Change one.` };
      seen.add(key);
      return null;
    };
    for (const n of draft.networks) {
      const at = `lnr-net-${n.key}`, wrong = named(n, `${at}-name`, "Give the network a name.");
      if (wrong) return wrong;
      if (n.kind === "derived" && !draft.networks.some(o => o.key === n.from && o.kind === "lines")) return { at: `${at}-from`, say: "Choose the network with lines that it is derived from." };
      const decimals = lnrNumber(n.precision), offset = lnrNumber(n.gapOffset);
      if (decimals === null || decimals < 0 || decimals > 10 || decimals % 1) return { at: `${at}-precision`, say: "Give a whole number from 0 to 10." };
      if (n.gap !== "AddingEuclideanDistance" && !(offset >= 0)) return { at: `${at}-gapOffset`, say: "Give a number, 0 or more." };
      if (n.gap === "SteppingIncrement" && !(offset > 0)) return { at: `${at}-gapOffset`, say: "Give a number above 0." };
      if (n.kind !== "derived" && n.ids === "parts") {
        if (!n.parts.length) return { at: `${at}-addPart`, say: "Add the fields that a route ID is put together from." };
        for (const [i, p] of n.parts.entries()) {
          if (!p.name.trim()) return { at: `${at}-part-${i}-name`, say: "Give the field a name." };
          if (!/^[A-Za-z][A-Za-z0-9_]{0,30}$/.test(p.name.trim())) return { at: `${at}-part-${i}-name`, say: "A field name has up to 31 letters, digits and _, and starts with a letter." };
          if (n.parts.findIndex(o => o.name.trim().toLowerCase() === p.name.trim().toLowerCase()) !== i) return { at: `${at}-part-${i}-name`, say: "Another part of the route ID has this field." };
          const length = lnrNumber(p.length);
          if (length === null || length < 0 || length > 255 || length % 1) return { at: `${at}-part-${i}-length`, say: "Give a whole number from 0 to 255." };
          if (p.place !== "None" && [...String(p.padding)].length !== 1) return { at: `${at}-part-${i}-padding`, say: "Give one character." };
        }
      }
      for (const [i, d] of n.dominance.entries()) {
        if (!d.name.trim()) return { at: `${at}-win-${i}-name`, say: "Give the rule a name." };
        if (!lnrWords(d.fields).length) return { at: `${at}-win-${i}-fields`, say: "Name at least one field." };
      }
    }
    for (const e of draft.events) { const wrong = named(e, `lnr-event-${e.key}-name`, "Give the event layer a name."); if (wrong) return wrong; }
    for (const m of draft.intersections) {
      const wrong = named(m, `lnr-meet-${m.key}-name`, "Give the intersection layer a name.");
      if (wrong) return wrong;
      if (!m.with.length) return { at: `lnr-meet-${m.key}-name`, say: "Choose what the routes are crossed with." };
    }
    return null;
  }

  /** What is sent of a set-up: names in the place of keys. */
  function lnrSend(draft, needsWkid) {
    const net = new Map(draft.networks.map(n => [n.key, n])), ev = new Map(draft.events.map(e => [e.key, e]));
    const called = key => net.get(key)?.name.trim() ?? null;
    return {
      name: draft.name.trim(), description: draft.description.trim(), ...(needsWkid ? { wkid: Number(draft.wkid) } : {}), hasZ: draft.hasZ, preventsConflicts: draft.preventsConflicts,
      networks: draft.networks.map(n => {
        const derived = n.kind === "derived", parts = !derived && n.ids === "parts";
        return { ...(n.id != null ? { id: n.id } : {}), name: n.name.trim(), unit: n.unit, precision: lnrNumber(n.precision), gap: n.gap, gapOffset: n.gap === "AddingEuclideanDistance" ? 0 : lnrNumber(n.gapOffset),
          supportsLines: n.kind === "lines", derivedFrom: derived ? called(n.from) : null, makesRouteIds: !derived && n.ids === "server",
          routeIdFields: parts ? n.parts.map(p => ({ ...p, name: p.name.trim(), length: lnrNumber(p.length), padding: p.place === "None" ? " " : String(p.padding) })) : [],
          routeIdSeparator: parts ? n.separator : "", remeasuresOnCartoRealign: n.remeasures,
          dominance: n.dominance.map(d => ({ name: d.name.trim(), fields: lnrWords(d.fields), event: d.event != null ? ev.get(d.event)?.name.trim() ?? null : null, greater: d.greater, numeric: d.numeric, exceptions: lnrWords(d.exceptions) })) };
      }),
      events: draft.events.map(e => {
        const on = net.get(e.network), line = on?.kind === "lines", over = draft.networks.some(n => n.kind === "derived" && n.from === e.network);
        return { ...(e.layerId != null ? { layerId: e.layerId } : {}), name: e.name.trim(), network: called(e.network), isLine: e.isLine, spans: e.isLine && line && e.spans, storesRouteName: e.storesRouteName,
          referentUnit: e.referentUnit || null, hasStation: e.hasStation, hasDerived: over && e.hasDerived,
          rules: Object.fromEntries(Object.entries(e.rules).filter(([a, r]) => r && r !== LNR_RULES[a]?.[0] && (r !== "HonorReferentLocation" || e.referentUnit))) };
      }),
      intersections: draft.intersections.map(m => ({ ...(m.layerId != null ? { layerId: m.layerId } : {}), name: m.name.trim(), network: called(m.network),
        routeField: m.routeField === "linename" && net.get(m.network)?.kind !== "lines" ? "routename" : m.routeField, heightTolerance: m.heightTolerance,
        with: m.with.map(w => (w.network != null ? { network: called(w.network), nameField: w.nameField || null, separator: w.separator } : { layerId: w.layerId, nameField: w.nameField || null, separator: w.separator })) })),
    };
  }

  /** The networks and layers that a set-up leaves out, by name. */
  const lnrGone = (definition, draft) => !definition ? [] : [
    ...lnrList(definition.networks).filter(n => !draft.networks.some(d => d.id === n.id)),
    ...lnrList(definition.events).filter(e => !draft.events.some(d => d.layerId === e.layerId)),
    ...lnrList(definition.intersections).filter(i => !draft.intersections.some(d => d.layerId === i.layerId))].map(o => o.name);

  /** The field that most likely holds something, by the names it usually has. */
  function lnrGuess(fields, ...words) {
    const flat = s => String(s || "").toLowerCase().replace(/[^a-z0-9]/g, "");
    for (const w of words) { const hit = fields.find(f => flat(f.name) === w) || fields.find(f => flat(f.alias) === w); if (hit) return hit.name; }
    return "";
  }

  /** Longitude and latitude as they are written on a map. */
  const lnrPlace = (x, y) => `${y.toFixed(6)}, ${x.toFixed(6)}`;

  const pure = { LNR_RULES, lnrDraft, lnrAgainDraft, lnrWrong, lnrSend, lnrGone, lnrGuess, lnrPlace, lnrNewNetwork, lnrNewEvent, lnrNewMeeting, lnrWords, lnrNumber };
  if (typeof module !== "undefined" && module.exports) { module.exports = pure; return; }

  // --------------------------------------------------------------------------------------------------- words and requests

  const $ = id => document.getElementById(id);
  const LNR_UNITS = [["Meters", "Metres", "m"], ["Kilometers", "Kilometres", "km"], ["Feet", "Feet", "ft"], ["FeetUs", "Feet (US survey)", "ft"], ["Yards", "Yards", "yd"], ["Miles", "Miles", "mi"],
    ["MilesUs", "Miles (US survey)", "mi"], ["NauticalMiles", "Nautical miles", "nmi"]];
  const lnrUnit = u => LNR_UNITS.find(x => x[0] === u) || [u, u, ""];
  const LNR_AFTER = { Calibrate: "After its measures change", Retire: "After a part of it is retired", Reassign: "After a part goes to another route", Extend: "After it is extended", Realign: "After it is realigned",
    Reverse: "After it is reversed", CartoRealign: "After its line is redrawn more accurately" };
  const LNR_DOES = { StayPut: "Stay in place", Retire: "End the event", Move: "Move with its measure", Snap: "Stay in place on another route", Cover: "Cover the new part too",
    HonorRouteMeasure: "Keep the measure", HonorReferentLocation: "Keep the distance to its reference point" };
  const LNR_NOW = "todate IS NULL";
  const LNR_MERCATOR = new Set([3857, 102100, 102113, 900913, 3785]);
  const LNR_MERCATOR_SAYS = "Lengths measured in Web Mercator are wrong, and more so the farther a place is from the equator. A national grid, a state plane or a UTM zone measures them right.";

  /** The server's sentences this page shows, so that each has its translation. */
  const LNR_SAID = [
    "A view has no linear referencing system of its own. Set it up on the service the view shows.",
    "A linear referencing system is kept in a hosted feature service. This one shows registered data.",
    "This service has a network. A linear referencing system is set up in a service of its own.",
    "This service has a parcel fabric. A linear referencing system is set up in a service of its own.",
    "The system's own layers are added to the service, which its versions do not allow. Turn versions off, set up the system, and turn them on again.",
    "Routes are measured along lines in a plane, and {0} is in degrees. Use a projected coordinate system for the area, such as a national grid, a state plane or a UTM zone.",
    "The server does not know the coordinate system {0}. Check the number.",
    "'{0}' has no letter or digit that a table's name can have. Put one in it.",
    "'{0}' is what the system calls a layer of its own. Choose another name.",
    "{0} has {1} routes. Delete them before the network is taken out of the system.",
    "{0} has {1} routes. What they measure in, whether they lie on lines and how their ids are made is set while there are none.",
    "'{0}' has no GlobalIDs, by which an intersection knows what it is with. Add them on the layer's page first.",
    "Route {0} was left out: it has no length.", "Route {0} was left out: it ends before it begins.", "Route {0} was left out: another route has this ID for the same dates.",
    "Route {0}: the one that was there was replaced.", "Route {0}: the one that was there ended.",
    "Row {0}, route {1}: it has no measures.", "Row {0}, route {1}: it has no line.", "Row {0}, route {1}: a measure of its start or its end is missing.",
    "Row {0}: no route ID.", "Row {0}: there is no route {1}.", "Row {0}: not within the measures of route {1}.", "Row {0}: only partly on route {1}.",
    "Rows {0}: no route ID.", "Rows {0}: there is no route {1}.", "Rows {0}: not within the measures of route {1}.", "Rows {0}: only partly on route {1}.",
    "{0} rows have no event id: {1}. Fill it in, or send 'generateEventIdGuid' as true.",
    "'{0}' has {1} features, and up to {2} are loaded at once. Choose fewer with 'where'.",
  ];

  const lnrPath = s => (s.folder ? `${encodeURIComponent(s.folder)}/` : "") + encodeURIComponent(s.name);
  const lnrUrl = (s, layer = "") => `/rest/services/${lnrPath(s)}/FeatureServer${layer === "" ? "" : `/${layer}`}`;
  const lnrServer = (s, more = "") => `/rest/services/${lnrPath(s)}/MapServer/exts/LRServer${more}`;
  const lnrAdmin = s => `/admin/services/${encodeURIComponent(s.name)}/lrs?folder=${encodeURIComponent(s.folder)}`;
  const lnrService = s => (s.folder ? `${s.folder}/${s.name}` : s.name);
  const lnrWord = say => (typeof root.GraticulaI18n?.translate === "function" && root.GraticulaI18n.translate(say)) || say;

  /** A request whose failure is a sentence, also when there was no answer at all. */
  async function lnrApi(url, options) {
    try { return await api(url, options); } catch (e) {
      if (!e.status && e instanceof TypeError) throw new Error("The server could not be reached. Try again.");
      throw e;
    }
  }

  async function lnrAsk(url, form) {
    const answer = await lnrApi(url, form && { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: new URLSearchParams({ ...form, f: "json" }) });
    if (answer?.error) throw new Error(answer.error.message || "The server refused it.");
    return answer;
  }

  const lnrCount = async (s, layer, where) => (await lnrAsk(`${lnrUrl(s, layer)}/query`, { where, returnCountOnly: "true" })).count || 0;

  /** An operation that is answered with a job: what it said when it was done, and its result. */
  async function lnrJob(s, operation, form) {
    const started = await lnrAsk(lnrServer(s, operation), form);
    for (let i = 0; ; i++) {
      const job = await lnrAsk(`${new URL(started.statusURL, location.href).pathname}?f=json`);
      if (job.status === "esriJobSucceeded") return { said: lnrList(job.messages).map(m => m.description), result: Object.entries(job).find(([k]) => k.endsWith("JobResult"))?.[1] || {} };
      if (/Failed|Cancel|TimedOut/.test(job.status || "")) throw new Error(lnrList(job.messages).at(-1)?.description || "The server refused it.");
      await new Promise(r => setTimeout(r, Math.min(3000, 300 * (i + 1))));
    }
  }

  let lnrSaying = 0;
  /** What was said last, before it is on the page. */
  let lnrLast = "";

  /** A line in a live region that is already on the page, emptied first so the same sentence twice is said twice. */
  function lnrSay(message, bad = false, heard = false) {
    lnrLast = message;
    const line = $("lnrSays");
    clearTimeout(lnrSaying);
    if (!line) return;
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    // What the page shows already is only read out here; the line keeps its room, so the buttons stay where they are.
    line.style.clipPath = heard ? "inset(50%)" : "";
    if (message) lnrSaying = setTimeout(() => { if ($("lnrSays") === line) line.textContent = message; }, 30);
  }

  // ------------------------------------------------------------------------------------------------ the block in Settings

  let lnrAt = null;
  function lnrItem() {
    if (typeof serviceItem !== "undefined" && serviceItem) return serviceItem;
    return lnrAt && { bare: lnrAt.name, folder: lnrAt.folder || "", title: lnrAt.name };
  }

  function lnrDraw(box, at) {
    if (!box) return;
    lnrAt = at;
    box.innerHTML = `
      <h4 id="lnrHead">Linear referencing</h4>
      <div class="setting"><span class="q">Status:</span>
        <span class="val" id="lnrState">reading…</span>
        <span><button type="button" class="tiny" data-lnr-open aria-describedby="lnrState" hidden>Set up linear referencing</button></span></div>
      <p class="hint">A linear referencing system says where something is by a route and the distance along it, such as kilometre 12.4 of a road. It keeps the routes and their
        history, and places what happens on them: accidents, speed limits, pipe sections. ArcGIS Pro's linear referencing tools edit it.</p>`;
    lnrReadState();
  }

  /** Whether the service has one: the layer of lines and routes is asked only where a table of the system's is among the tables. */
  async function lnrHas(at) {
    const doc = await lnrAsk(`/rest/services/${lnrPath(at)}/MapServer?f=json`);
    return String(doc.supportedExtensions || "").split(",").includes("LRServer");
  }

  async function lnrReadState() {
    const item = lnrItem();
    if (!item) return;
    try {
      const there = await lnrHas({ name: item.bare, folder: item.folder || "" }).catch(e => { if (e.status === 404 || e.status === 400) return false; throw e; });
      const line = $("lnrState");
      lnrFact(there);
      if (!line) return;
      line.textContent = there ? "Linear referencing system" : "No linear referencing system";
      const button = document.querySelector("#lnrBox [data-lnr-open]");
      button.textContent = there ? "Open linear referencing" : "Set up linear referencing";
      button.hidden = false;
      if (Date.now() < lnrRefocus && document.activeElement === document.body) button.focus();
    } catch (e) {
      if ($("lnrState")) $("lnrState").textContent = `Could not be read: ${e.message || e}`;
    }
  }

  /** The row among the service's facts, for everybody who may read it. */
  function lnrFact(on) {
    const list = $("svcFacts"), there = list?.querySelector("dd:has(> [data-lnr-open])");
    if (on && list && !there) list.insertAdjacentHTML("beforeend", `<dt>Linear referencing</dt><dd><button type="button" class="linkbtn" data-lnr-open>Open linear referencing</button></dd>`);
    else if (!on && there) { there.previousElementSibling?.remove(); there.remove(); }
  }

  /** Asked by the service's page where the service has the table that says which lines are whose. */
  async function lnrLook(at) {
    lnrAt = at;
    try { const there = await lnrHas(at); if (lnrAt === at) lnrFact(there); } catch { /* The page says nothing of it then. */ }
  }

  // ------------------------------------------------------------------------------------------------------- the dialog

  /** What the dialog shows: the service, its system, and the page it is on. */
  let lnr = null;
  let lnrReturn = null;
  /** Until when the way in takes the focus as the page is drawn again, which happens more than once. */
  let lnrRefocus = 0;
  /** What is under way, by service, with the sentence that says so. It goes on when the dialog is closed. */
  const lnrWorks = new Map();
  const lnrKey = s => `${s.folder}/${s.name}`;
  const lnrGoing = () => (lnr ? lnrWorks.get(lnrKey(lnr)) : undefined);
  const lnrWork = () => lnrGoing()?.saying;

  function lnrMark() {
    const busy = !!lnrWork();
    for (const b of $("lnrDialog").querySelectorAll("[data-lnr-act]")) if (busy) b.setAttribute("aria-disabled", "true"); else b.removeAttribute("aria-disabled");
  }

  async function lnrOpen(from) {
    const item = lnrItem();
    if (!item) return;
    lnrReturn = from;
    lnr = { name: item.bare, folder: item.folder || "", title: item.title || item.bare, manages: item.manages !== false && !item.isView, touched: false, page: "main" };
    $("lnrTitle").textContent = "Linear referencing";
    $("lnrBody").innerHTML = `<p class="hint">Loading the routes…</p>`;
    $("lnrFoot").innerHTML = `<p class="hint fill" id="lnrSays" role="status" aria-live="polite"></p><span id="lnrActions"></span>`;
    if (!$("lnrDialog").open) $("lnrDialog").showModal();
    $("lnrTitle").focus();
    await lnrMain();
  }

  /** Says something of a service whose dialog is closed. The sentence is translated by itself: behind a name it would be read as another. */
  function lnrTell(state, say, ok) {
    const all = `${state.title}: ${lnrWord(say)}`;
    toast(all, ok);
    if (lnr && $("lnrDialog")?.open && !lnrWork()) lnrSay(all, !ok);
  }

  /** Runs one piece of work: a second press does nothing, the pressed button keeps the focus, and a refusal is said. `over` says it is done where the dialog was closed meanwhile. */
  async function lnrDo(button, saying, work, over = null) {
    if (lnrWork()) return false;
    const state = lnr, key = lnrKey(state);
    const here = () => lnr === state || (!!lnr && lnrKey(lnr) === key && lnr.page === "main");
    lnrWorks.set(key, { saying: saying || "Loading…", over });
    button?.setAttribute("aria-disabled", "true");
    lnrMark();
    if (saying) lnrSay(saying);
    try {
      await work(state);
      if (!here() && over) lnrTell(state, over, true);
      return here();
    } catch (e) {
      // A refusal may belong to a field of the page that asked, while that page is still the one shown.
      if (e.lnrField && lnr === state && $(e.lnrField)) lnrFault(e.lnrField, e.message);
      else if (here()) lnrSay(e.message || String(e), true);
      else if (saying) lnrTell(state, String(e.message || e), false);
      return false;
    } finally {
      lnrWorks.delete(key);
      if (saying && lnr && lnrKey(lnr) === key && lnrLast === saying) lnrSay("");
      button?.removeAttribute("aria-disabled");
      lnrMark();
      if (!lnr) lnrReadState();
    }
  }

  /** The main page. When somebody went to another page meanwhile, or it was read again, this reading draws nothing. */
  async function lnrMain(say = "", focus = null, bad = false) {
    const state = lnr, turn = state.turn = (state.turn || 0) + 1;
    const late = () => lnr !== state || state.turn !== turn || state.page !== "main";
    state.page = "main";
    state.touched = false;
    state.draft = null;
    try {
      state.on = await lnrHas(state).catch(e => { if (e.status === 404 || e.status === 400) return false; throw e; });
      state.setup = state.manages ? await lnrAsk(lnrAdmin(state)) : null;
      if (state.on) await lnrNumbers(state);
      if (late()) { if (say && typeof say !== "function" && lnr !== state) lnrTell(state, say, !bad); return; }
      if (typeof say === "function") say = say();
      if (state.on) lnrDrawSystem(); else lnrDrawNone();
    } catch (e) {
      if (late()) return;
      $("lnrTitle").textContent = "Linear referencing";
      $("lnrBody").innerHTML = `<p>The routes could not be read.</p>`;
      $("lnrActions").innerHTML = `<button type="button" id="lnrAgain">Try again</button>`;
      lnrSay(e.message || String(e), true);
      $("lnrAgain").focus();
      return;
    }
    const going = lnrWork();
    if (going) { lnrMark(); if (!say) say = going; }
    lnrSay(say, bad);
    ([].concat(focus || []).map($).find(Boolean) || $("lnrTitle")).focus();
  }

  /** The system as everybody who may read the service sees it, and how much there is in it now. */
  async function lnrNumbers(state) {
    const [face, layers] = await Promise.all([lnrAsk(`${lnrServer(state)}?f=json`), lnrAsk(`${lnrServer(state, "/layers")}?f=json`)]);
    const units = { esriMeters: "Meters", esriKilometers: "Kilometers", esriFeet: "Feet", esriYards: "Yards", esriMiles: "Miles", esriNauticalMiles: "NauticalMiles" };
    state.system = { name: face.lrs?.[0]?.name || state.title, description: face.lrs?.[0]?.description || "" };
    state.edits = face.userMayEdit === true;
    state.behind = face.unprocessedEdits || 0;
    state.centerlines = face.centerlineLayers?.[0]?.id;
    state.networks = lnrList(layers.networkLayers).map(n => ({ layer: n.id, id: n.lrsNetworkId, name: n.name, lines: !!n.supportsLines, derived: !!n.isDerived, unit: units[n.unitsOfMeasure] || "Meters",
      parts: lnrList(n.routeIdFields).filter(f => f !== n.routeIdFieldName || lnrList(n.routeIdFields).length > 1), makes: !!n.autoGenerateRouteId, precision: n.measurePrecision ?? 3,
      events: lnrList(n.eventLayers).map(e => e.id), meetings: lnrList(n.intersectionLayers).map(i => i.id) }));
    const def = state.setup?.definition;
    for (const n of state.networks) { const d = def?.networks?.find(x => x.id === n.id); if (d) { n.unit = d.unit; n.from = def.networks.find(x => x.id === d.derivedFrom)?.name; } }
    const on = id => state.networks.find(n => n.events.includes(id) || n.meetings.includes(id));
    state.events = lnrList(layers.eventLayers).map(e => ({ layer: e.id, name: e.name, line: e.type === "esriLRSLinearEventLayer", network: on(e.id), fields: lnrList(e.fields) }));
    state.meetings = lnrList(layers.intersectionLayers).map(i => ({ layer: i.id, name: i.name, network: on(i.id) }));
    await Promise.all(state.events.map(async e => { e.off = await lnrCount(state, e.layer, `(${LNR_NOW}) AND locerror <> 'No Error'`); }));
    await Promise.all([...state.networks, ...state.events].map(async o => { o.now = await lnrCount(state, o.layer, LNR_NOW); }).concat(state.meetings.map(async o => { o.now = await lnrCount(state, o.layer, "1=1"); })));
  }

  function lnrDrawNone() {
    const s = lnr, refused = s.setup?.refusal || (s.setup?.unit?.name === "degrees" ? "This service is in degrees, and routes are measured in a plane. Set them up in a service with a projected coordinate system." : "");
    $("lnrTitle").textContent = "Linear referencing";
    $("lnrBody").innerHTML = `<p>This service has no linear referencing system.</p>
      ${!s.manages ? `<p class="hint">Its owner or an administrator can set one up.</p>` : refused ? `<p class="untwarn">${h(refused)}</p>` : `
      <p class="hint">Say which networks of routes you keep, such as all roads, and what happens on them, such as accidents and speed limits. The server adds a layer for each. It also adds a few layers of its own,
        such as centrelines and calibration points.</p>
      <p class="hint">Then load routes and events from layers that you have already.</p>`}`;
    $("lnrActions").innerHTML = s.manages && !refused ? `<button type="button" class="primary" id="lnrSetUp" data-lnr-act>Set up linear referencing</button>` : "";
  }

  const lnrCell = (label, value) => `<td><span class="untlabel" aria-hidden="true"><span>${label}</span>:</span> ${value}</td>`;
  const lnrName = name => `<bdi translate="no">${h(name)}</bdi>`;

  function lnrDrawSystem() {
    const s = lnr, routes = s.networks.reduce((n, x) => n + x.now, 0), events = s.events.reduce((n, x) => n + x.now, 0), off = s.events.reduce((n, x) => n + x.off, 0), follows = s.events.length > 0;
    $("lnrTitle").innerHTML = lnrName(s.system.name);
    $("lnrBody").innerHTML = `
      ${s.system.description ? `<p translate="no">${h(s.system.description)}</p>` : ""}
      <dl class="untfacts"><div><dt>Routes now</dt><dd id="lnrRoutes">${num(routes)}</dd></div>${follows ? `<div><dt>Events now</dt><dd>${num(events)}</dd></div>` : ""}
        ${off ? `<div><dt>Events not on their route</dt><dd id="lnrOff">${num(off)}</dd></div>` : ""}
        ${s.edits && follows && s.behind ? `<div><dt>Route edits to apply to events</dt><dd id="lnrBehind">${num(s.behind)}</dd></div>` : ""}</dl>
      ${s.edits && follows && s.behind ? `<p class="hint">Events keep their old place until they are updated. What each event layer does after an edit is part of the set-up.</p>` : ""}
      ${off ? `<p class="hint">These events name a route that is not there, or a measure that is not on it. When you add the route, they are placed. If the route is there, correct the event.</p>` : ""}
      <div class="row">${s.edits && follows && s.behind ? `<button type="button" class="primary" id="lnrFollow" data-lnr-act>Update the events</button>` : ""}
        ${routes ? `<button type="button" id="lnrFind" data-lnr-act>Find a place on a route</button>` : ""}
        <a class="btn" href="webmap.html?service=${encodeURIComponent(lnrService(s))}" target="_blank" rel="noopener">Open in Map Viewer<span class="sr-only"> (new tab)</span></a></div>
      ${!s.edits ? `<p class="hint">You can view the routes. To load or update them, you need edit access to the service.</p>` : ""}
      <table><caption><b>Networks</b></caption>
        <thead><tr><th scope="col">Network</th><th scope="col">Kind</th><th scope="col">Measured in</th><th scope="col">Routes</th></tr></thead>
        <tbody>${s.networks.map(n => `<tr><th scope="row">${lnrName(n.name)}</th>${lnrCell("Kind", n.derived ? n.from ? `<span>Derived from</span> ${lnrName(n.from)}` : "Derived" : n.lines ? "Routes on lines" : "Routes")}
          ${lnrCell("Measured in", lnrUnit(n.unit)[1])}${lnrCell("Routes", num(n.now))}</tr>`).join("")}</tbody></table>
      ${follows ? `<table><caption><b>Event layers</b></caption>
        <thead><tr><th scope="col">Layer</th><th scope="col">Network</th><th scope="col">Shape</th><th scope="col">Events</th></tr></thead>
        <tbody>${s.events.map(e => `<tr><th scope="row">${lnrName(e.name)}</th>${lnrCell("Network", lnrName(e.network?.name || ""))}${lnrCell("Shape", e.line ? "Lines" : "Points")}${lnrCell("Events", `${num(e.now)}${e.off ? ` <span class="untcount">${e.off === 1 ? "1 is not on its route" : `${num(e.off)} are not on their route`}</span>` : ""}`)}</tr>`).join("")}</tbody></table>` : ""}
      ${s.meetings.length ? `${s.edits ? `<p class="hint">Find the intersections again after routes are added or edited.</p>` : ""}<table><caption><b>Intersections</b></caption>
        <thead><tr><th scope="col">Layer</th><th scope="col">Network</th><th scope="col">Intersections</th>${s.edits ? `<th scope="col"><span class="sr-only">Action</span></th>` : ""}</tr></thead>
        <tbody>${s.meetings.map(m => `<tr><th scope="row" id="lnrMeet${m.layer}">${lnrName(m.name)}</th>${lnrCell("Network", lnrName(m.network?.name || ""))}${lnrCell("Intersections", num(m.now))}
          ${s.edits ? `<td><button type="button" class="tiny" id="lnrCross${m.layer}" data-lnr-cross="${m.layer}" data-lnr-act aria-describedby="lnrMeet${m.layer}">${m.now ? "Find again" : "Find intersections"}</button></td>` : ""}</tr>`).join("")}</tbody></table>` : ""}
      ${s.setup ? `<h4>Set-up</h4><div class="row"><button type="button" id="lnrChange" data-lnr-act>Change the networks and layers</button>
        <button type="button" class="danger" id="lnrRemove" data-lnr-act>Remove linear referencing</button></div>` : ""}`;
    $("lnrActions").innerHTML = !s.edits ? "" : `${s.events.length && routes ? `<button type="button" class="${events ? "" : "primary"}" id="lnrAddEvents" data-lnr-act>Add events</button> ` : ""}<button type="button" class="${routes ? "" : "primary"}" id="lnrAddRoutes" data-lnr-act>Add routes</button>`;
  }

  async function lnrFollow(button) {
    let count = 0;
    if (await lnrDo(button, "Updating the events…", async at => {
      for (const n of at.networks.filter(x => !x.derived && x.events.length)) count += Number((await lnrJob(at, `/networkLayers/${n.layer}/applyEventBehaviors`, {})).result.changedEvents || 0);
      const derived = lnrList(at.setup?.definition?.events).filter(e => e.hasDerived).map(e => e.networkId);
      for (const id of new Set(derived)) await lnrJob(at, `/networkLayers/${at.networks.find(n => n.id === id).layer}/deriveEventMeasures`, { updateAllEvents: "true" });
    }, "The events are updated.")) await lnrMain(count === 1 ? "1 event was updated." : count ? `${num(count)} events were updated.` : "No event had to change.", ["lnrFind", "lnrTitle"]);
  }

  async function lnrCross(button) {
    const layer = button.dataset.lnrCross, state = lnr;
    const found = () => { const now = state.meetings.find(m => m.layer === Number(layer))?.now || 0; return now === 1 ? "1 intersection was found." : now ? `${num(now)} intersections were found.` : "No routes cross."; };
    if (await lnrDo(button, "Finding the intersections…", at => lnrJob(at, `/intersectionLayers/${layer}/generateIntersections`, {}), "The intersections are found.")) await lnrMain(found, `lnrCross${layer}`);
  }

  async function lnrRemove(button) {
    const state = lnr;
    if (!await askServerConfirm({ title: "Remove linear referencing?", body: "The routes and events can no longer be edited as such. Every layer and feature stays. If you set it up here again, it starts from what it is now.", action: "Remove linear referencing" }) || lnr !== state) return;
    if (await lnrDo(button, "Removing linear referencing…", at => lnrApi(lnrAdmin(at), { method: "DELETE" }), "Linear referencing was removed.")) { lnrReadState(); await lnrMain("Linear referencing was removed.", "lnrSetUp"); }
  }

  // ------------------------------------------------------------------------------------------------- a place on a route

  const lnrOptions = (all, value) => all.map(([v, word, own, key, none]) => `<option value="${h(String(v))}"${key != null ? ` data-lnr-called="${key}" data-none="${h(none)}"` : ""}${String(v) === String(value ?? "") ? " selected" : ""}${own === true ? ` translate="no"` : ""}>${h(word)}</option>`).join("");
  const lnrField = (id, label, control, hint = "") => `<div class="stacked"><label for="${id}">${label}</label>${control}${hint ? `<span class="hint" id="${id}-hint">${hint}</span>` : ""}</div>`;
  const lnrSql = text => `'${String(text).replaceAll("'", "''")}'`;

  function lnrPageOf(page, title, body, actions) {
    lnr.page = page;
    lnr.touched = false;
    lnrSay("");
    $("lnrTitle").textContent = title;
    $("lnrBody").innerHTML = body;
    $("lnrActions").innerHTML = `<button type="button" class="ghost" id="lnrBack" data-lnr-act>Back</button> ${actions}`;
    $("lnrBody").scrollTop = 0;
    $("lnrTitle").focus();
  }

  function lnrFind() {
    const s = lnr, with_ = s.networks.filter(n => n.now);
    lnrPageOf("find", "Find a place on a route", `
      ${lnrField("lnr-find-net", "Network", `<select id="lnr-find-net">${lnrOptions(with_.map(n => [n.layer, n.name, true]), with_[0].layer)}</select>`)}
      <div class="untpair">${lnrField("lnr-find-route", "Name or ID of the route", `<input type="text" id="lnr-find-route" list="lnrRouteList" autocomplete="off"><datalist id="lnrRouteList"></datalist>`)}
        ${lnrField("lnr-find-measure", "Measure on the route", `<input type="text" inputmode="decimal" id="lnr-find-measure" autocomplete="off" aria-describedby="lnr-find-measure-hint">`, `<span id="lnrFindUnit"></span>`)}</div>
      <div id="lnrFound"></div>`, `<button type="button" class="primary" id="lnrSeek" data-lnr-act>Find</button>`);
    lnrFindNetwork();
  }

  async function lnrFindNetwork() {
    const s = lnr, n = s.networks.find(x => x.layer === Number($("lnr-find-net").value));
    $("lnrFindUnit").textContent = lnrUnit(n.unit)[1];
    $("lnrFound").innerHTML = "";
    try {
      const got = await lnrAsk(`${lnrUrl(s, n.layer)}/query`, { where: LNR_NOW, outFields: "routename,routeid", returnGeometry: "false", orderByFields: "routename", resultRecordCount: "500" });
      if (lnr !== s || s.page !== "find" || Number($("lnr-find-net").value) !== n.layer) return;
      $("lnrRouteList").innerHTML = [...new Set(lnrList(got.features).map(f => f.attributes.routename || f.attributes.routeid).filter(Boolean))].map(v => `<option value="${h(v)}"></option>`).join("");
    } catch { /* The names are a help only. */ }
  }

  async function lnrSeek(button) {
    const s = lnr, n = s.networks.find(x => x.layer === Number($("lnr-find-net").value)), typed = $("lnr-find-route").value.trim(), measure = lnrNumber($("lnr-find-measure").value);
    $("lnrFound").innerHTML = "";
    if (!typed) { lnrFault("lnr-find-route", "Give the name or the ID of a route."); return; }
    if (measure === null) { lnrFault("lnr-find-measure", "Write the measure as a number without thousands separators, such as 1234.5."); return; }
    // Capital or not is the same name, in every alphabet: the names that are offered are compared here, and others by the database.
    const route = [...$("lnrRouteList").options].map(o => o.value).find(v => v.localeCompare(typed, undefined, { sensitivity: "accent" }) === 0) || typed;
    let found = null;
    const said = await lnrDo(button, "Looking for it…", async at => {
      const got = await lnrAsk(`${lnrUrl(at, n.layer)}/query`, { where: `(${LNR_NOW}) AND (routename = ${lnrSql(route)} OR routeid = ${lnrSql(route)} OR UPPER(routename) = ${lnrSql(route.toUpperCase())} OR UPPER(routeid) = ${lnrSql(route.toUpperCase())})`, outFields: "routename,routeid", returnGeometry: "true", returnM: "true", resultRecordCount: "50" });
      const rows = lnrList(got.features), ids = [...new Set(rows.map(f => f.attributes.routeid))];
      if (!ids.length) throw Object.assign(new Error("There is no such route in this network."), { lnrField: "lnr-find-route" });
      const places = lnrList((await lnrAsk(lnrServer(at, `/networkLayers/${n.layer}/measureToGeometry`), { locations: JSON.stringify(ids.map(routeId => ({ routeId, measure }))), outSR: "4326" })).locations);
      found = places.map((p, i) => ({ id: ids[i], name: rows.find(f => f.attributes.routeid === ids[i])?.attributes.routename, points: lnrList(p.geometry?.points).length ? p.geometry.points : p.geometry?.x != null ? [[p.geometry.x, p.geometry.y]] : [] }));
      if (!found.some(f => f.points.length)) {
        const all = rows.flatMap(f => lnrList(f.geometry?.paths).flat()).map(p => p.at(-1)).filter(Number.isFinite);
        throw Object.assign(new Error(all.length ? `This route has no such measure. Its measures go from ${num(Math.min(...all))} to ${num(Math.max(...all))}.` : "This route has no measures yet."), { lnrField: "lnr-find-measure" });
      }
    });
    if (!said || lnr !== s || s.page !== "find" || !found) return;
    const rows = found.flatMap(f => f.points.map(p => ({ ...f, p })));
    $("lnrFound").innerHTML = `<ul class="untlist">${rows.map((f, i) => `<li><span><b>${lnrName(f.name || f.id)}</b> <span class="untcount" translate="no">${h(f.id)}</span><br><span><span>Measure</span>: <span translate="no">${num(measure)} ${h(lnrUnit(n.unit)[2])}</span></span><br><span>Latitude, longitude</span>: <span translate="no" id="lnrPlace${i}">${h(lnrPlace(f.p[0], f.p[1]))}</span></span>
      <a href="webmap.html?service=${encodeURIComponent(lnrService(s))}&center=${f.p[0]},${f.p[1]}&level=17" target="_blank" rel="noopener" aria-describedby="lnrPlace${i}">Show on the map<span class="sr-only"> (new tab)</span></a></li>`).join("")}</ul>`;
    s.touched = false;
    lnrSay(rows.length === 1 ? "Found. The place is listed above." : `Found in ${num(rows.length)} places, listed above.`);
  }

  // ------------------------------------------------------------------------------------------------------- the set-up

  const lnrNeedsWkid = s => !s.setup.definition && !Number.isInteger(s.setup.srid);

  function lnrSetUp() {
    const s = lnr;
    lnrPageOf("setup", s.setup.definition ? "Change the networks and layers" : "Set up linear referencing", "", `<button type="button" class="primary" id="lnrSave" data-lnr-act>${s.setup.definition ? "Save" : "Set up linear referencing"}</button>`);
    s.draft = !s.setup.definition && s.setup.earlier ? lnrAgainDraft(s.setup.earlier, s.setup.counts, s.title) : lnrDraft(s.setup.definition, s.title);
    s.open = new Set();
    lnrDrawSetup();
    $("lnrBody").scrollTop = 0;
  }

  const lnrText = (id, path, value, more = "") => `<input type="text" id="${id}" data-lnr-set="${path}" autocomplete="off" value="${h(value ?? "")}"${more}>`;
  const lnrPick = (id, path, all, value, more = "") => `<select id="${id}" data-lnr-set="${path}"${more}>${lnrOptions(all, value)}</select>`;
  const lnrTick = (id, path, on, label, hint = "") => `<label class="check"><input type="checkbox" id="${id}" data-lnr-set="${path}"${on ? " checked" : ""}> <span>${label}${hint ? `<br><span class="hint">${hint}</span>` : ""}</span></label>`;
  const lnrMore = (key, body) => `<details data-lnr-more="${key}"${lnr.open.has(key) ? " open" : ""}><summary>More settings</summary><div>${body}</div></details>`;

  function lnrDrawSetup(focus = null) {
    const s = lnr, d = s.draft, top = $("lnrBody").scrollTop, needs = lnrNeedsWkid(s), fresh = !s.setup.definition;
    $("lnrBody").innerHTML = `
      ${fresh && s.setup.earlier ? `<p class="hint">This service had a linear referencing system. The form starts from it, and its layers are used again under the same names.</p>` : ""}
      ${lnrField("lnr-name", "Name", lnrText("lnr-name", "name", d.name, ` maxlength="64"`))}
      ${lnrField("lnr-description", "Description (optional)", lnrText("lnr-description", "description", d.description, ` maxlength="2000"`))}
      ${needs ? lnrField("lnr-wkid", "Coordinate system", lnrText("lnr-wkid", "wkid", d.wkid, ` inputmode="numeric" aria-describedby="lnr-wkid-hint"`),
        "The number (WKID) of a projected coordinate system, such as 5254 for TUREF / TM30. It cannot be changed later.") : ""}
      <p class="untwarn" id="lnrMercator"${LNR_MERCATOR.has(needs ? Number(d.wkid) : fresh ? s.setup.srid : 0) ? "" : " hidden"}>${LNR_MERCATOR_SAYS}</p>
      <h4 id="lnrNetworksHead" tabindex="-1">Networks</h4>
      ${d.networks.map((n, i) => lnrDrawNetwork(n, i)).join("")}
      <div class="row"><button type="button" id="lnrAddNetwork">Add a network</button></div>
      <h4 id="lnrEventsHead" tabindex="-1">Event layers</h4>
      <p class="hint">An event layer holds what lies on routes: a point at a measure, or a line from one measure to another. Add your own fields on the layer's page afterwards.</p>
      ${d.events.map((e, i) => lnrDrawEvent(e, i)).join("")}
      <div class="row"><button type="button" id="lnrAddEvent">Add an event layer</button></div>
      <h4 id="lnrMeetingsHead" tabindex="-1">Intersections</h4>
      <p class="hint">An intersection layer has a point wherever a route crosses another route, or a feature of another layer.</p>
      ${d.intersections.map((m, i) => lnrDrawMeeting(m, i)).join("")}
      <div class="row"><button type="button" id="lnrAddMeeting">Add an intersection layer</button></div>
      <h4>Editing</h4>
      ${fresh ? lnrTick("lnr-hasZ", "hasZ", d.hasZ, "Keep heights", "Routes and events then have elevations. It cannot be changed later.") : ""}
      ${lnrTick("lnr-prevents", "preventsConflicts", d.preventsConflicts, "Lock routes while they are edited", "It works in a service with versions: whoever edits a route in a version locks it for the others until the version is posted.")}`;
    $("lnrBody").scrollTop = top;
    if (focus) $(focus)?.focus();
  }

  /** A name of the set-up, wherever it stands: written again in place when it is changed. */
  const lnrCalled = (one, none = "") => `<bdi data-lnr-called="${one.key}" data-none="${h(none)}"${one.name.trim() ? ` translate="no"` : ""}>${h(one.name.trim() || none)}</bdi>`;
  const lnrChoice = (one, none) => [one.key, one.name.trim() || none, !!one.name.trim(), one.key, none];
  const lnrLegend = (one, none) => `<legend>${lnrCalled(one, none)}</legend>`;
  const lnrDrop = (path, what, one) => `<div class="row"><button type="button" class="tiny ghost" data-lnr-drop="${path}">${what}<span class="sr-only"> ${lnrCalled(one)}</span></button></div>`;

  function lnrRename(one) {
    for (const at of $("lnrBody").querySelectorAll(`[data-lnr-called="${one.key}"]`)) {
      const name = one.name.trim();
      if (name) at.setAttribute("translate", "no"); else at.removeAttribute("translate");
      at.textContent = name || at.dataset.none;
    }
  }

  function lnrDrawNetwork(n, i) {
    const s = lnr, d = s.draft, at = `lnr-net-${n.key}`, p = `networks.${i}`, routes = n.kept || (n.id != null && s.networks?.find(x => x.id === n.id)?.now) || 0, fixed = routes > 0, tied = fixed ? ` ${at}-fixed` : "", off = fixed ? " disabled" : "", said = fixed ? ` aria-describedby="${at}-fixed"` : "";
    const lines = d.networks.filter(o => o.key !== n.key && o.kind === "lines").map(o => lnrChoice(o, "New network"));
    return `<fieldset id="${at}" tabindex="-1">${lnrLegend(n, "New network")}
      <div class="untpair">${lnrField(`${at}-name`, "Name of the network", lnrText(`${at}-name`, `${p}.name`, n.name, ` maxlength="60"`))}
        ${lnrField(`${at}-unit`, "Measured in", lnrPick(`${at}-unit`, `${p}.unit`, LNR_UNITS, n.unit, fixed ? off + said : ` aria-describedby="${at}-unit-hint"`), fixed ? "" : "Use the unit your data has. It cannot be changed once there are routes.")}</div>
      ${fixed ? `<p class="hint" id="${at}-fixed">${routes === 1 ? "The unit, the kind and the route IDs cannot be changed, because the network has 1 route." : `The unit, the kind and the route IDs cannot be changed, because the network has ${num(routes)} routes.`}</p>` : ""}
      ${lnrField(`${at}-kind`, "Kind", lnrPick(`${at}-kind`, `${p}.kind`, [["plain", "Separate routes (roads)"], ["lines", "Routes joined into lines (pipelines)"],
        ...(n.kind === "derived" || lines.length ? [["derived", "Derived: one route for each line of another network"]] : [])], n.kind, `${off} data-lnr-again aria-describedby="${at}-kind-hint${tied}"`),
        n.kind === "lines" ? "Engineering routes one after another make a line, and an event may run over several of them. You can then add a derived network, which measures each line from end to end." : n.kind === "derived" ? "The server makes its routes, measured from one end of the line to the other." : "Each route is measured by itself, as in a road network.")}
      ${n.kind === "derived" ? lnrField(`${at}-from`, "Derived from", lnrPick(`${at}-from`, `${p}.from`, [...(n.from == null ? [["", "Choose a network"]] : []), ...lines], n.from, off + said))
        : lnrField(`${at}-ids`, "Route IDs", lnrPick(`${at}-ids`, `${p}.ids`, [["given", "Your own, from a field"], ["parts", "Put together from several fields"], ["server", "Made by the server"]], n.ids, `${off} data-lnr-again${n.ids !== "parts" ? ` aria-describedby="${at}-ids-hint${tied}"` : said}`),
          n.ids === "server" ? "Events that name a route by your own number will not find it. Choose this only if your events do not exist yet." : n.ids === "given" ? "For example a road number. Events name their route by it." : "")}
      ${n.kind !== "derived" && n.ids === "parts" ? `<div role="group" aria-label="Fields of the route ID"><ul class="untrows">${n.parts.map((q, j) => lnrDrawPart(q, j, at, p, off)).join("")}</ul>
        ${fixed ? "" : `<div class="row"><button type="button" class="tiny" id="${at}-addPart" data-lnr-add="${p}.parts">Add a field</button></div>`}
        ${lnrField(`${at}-separator`, "Separator", lnrText(`${at}-separator`, `${p}.separator`, n.separator, ` maxlength="5"${off} aria-describedby="${at}-separator-hint"`), "Up to 5 characters, such as a hyphen. Leave it empty for none.")}</div>` : ""}
      ${lnrMore(at, `
        <div class="untpair">${lnrField(`${at}-precision`, "Decimals of a measure", lnrText(`${at}-precision`, `${p}.precision`, n.precision, ` inputmode="numeric"`))}
          ${lnrField(`${at}-gap`, "A gap in a route adds", lnrPick(`${at}-gap`, `${p}.gap`, [["AddingEuclideanDistance", "Its straight length"], ["AddingIncrement", "A fixed length"], ["SteppingIncrement", "Up to the next multiple"]], n.gap, " data-lnr-again"))}
          ${n.gap !== "AddingEuclideanDistance" ? lnrField(`${at}-gapOffset`, n.gap === "AddingIncrement" ? "The fixed length" : "The multiple", lnrText(`${at}-gapOffset`, `${p}.gapOffset`, n.gapOffset, ` inputmode="decimal"`)) : ""}</div>
        ${n.kind === "derived" ? "" : `${lnrTick(`${at}-remeasures`, `${p}.remeasures`, n.remeasures, "Recalculate the measures when a line is redrawn more accurately", "Otherwise a route keeps the measures it has, whatever its new length.")}
        <h5>Which route comes first</h5>
        <p class="hint">Where several routes lie on the same road, these rules are tried one after another, for example the lowest road class.</p>
        <ul class="untrows">${n.dominance.map((w, j) => lnrDrawWin(w, j, n, at, p)).join("")}</ul>
        <div class="row"><button type="button" class="tiny" id="${at}-addWin" data-lnr-add="${p}.dominance">Add a rule</button></div>`}`)}
      ${d.networks.length > 1 ? lnrDrop(p, "Remove this network", n) : ""}</fieldset>`;
  }

  const lnrDrawPart = (q, j, at, p, off) => `<li>
    ${lnrField(`${at}-part-${j}-name`, "Field", lnrText(`${at}-part-${j}-name`, `${p}.parts.${j}.name`, q.name, ` maxlength="31"${off}`))}
    ${lnrField(`${at}-part-${j}-length`, "Length (0 for any)", lnrText(`${at}-part-${j}-length`, `${p}.parts.${j}.length`, q.length, ` inputmode="numeric"${off}`))}
    ${lnrField(`${at}-part-${j}-place`, "Pad to this length", lnrPick(`${at}-part-${j}-place`, `${p}.parts.${j}.place`, [["None", "No"], ["Left", "At the start"], ["Right", "At the end"], ["LeftAndRight", "At both ends"]], q.place, `${off} data-lnr-again`))}
    ${q.place !== "None" ? lnrField(`${at}-part-${j}-padding`, "With the character", lnrText(`${at}-part-${j}-padding`, `${p}.parts.${j}.padding`, q.padding, ` maxlength="1"${off}`)) : ""}
    ${off ? "" : `<button type="button" class="tiny ghost" data-lnr-drop="${p}.parts.${j}">Remove<span class="sr-only"> <span>the field</span> ${lnrName(q.name)}</span></button>`}</li>`;

  function lnrDrawWin(w, j, n, at, p) {
    const id = `${at}-win-${j}`, q = `${p}.dominance.${j}`, events = lnr.draft.events.filter(e => e.network === n.key).map(e => lnrChoice(e, "New event layer"));
    return `<li>${lnrField(`${id}-name`, "Name of the rule", lnrText(`${id}-name`, `${q}.name`, w.name, ` maxlength="60"`))}
      ${lnrField(`${id}-event`, "Values of", lnrPick(`${id}-event`, `${q}.event`, [["", "The route"], ...events], w.event))}
      ${lnrField(`${id}-fields`, "Fields", lnrText(`${id}-fields`, `${q}.fields`, w.fields, ` aria-describedby="${id}-fields-hint"`), "Several are separated by commas.")}
      ${lnrField(`${id}-greater`, "First is", lnrPick(`${id}-greater`, `${q}.greater`, [["true", "The greatest value"], ["false", "The lowest value"]], w.greater))}
      ${lnrField(`${id}-numeric`, "Compared as", lnrPick(`${id}-numeric`, `${q}.numeric`, [["true", "Numbers"], ["false", "Text"]], w.numeric))}
      ${lnrField(`${id}-exceptions`, "Values that always win (optional)", lnrText(`${id}-exceptions`, `${q}.exceptions`, w.exceptions))}
      <button type="button" class="tiny ghost" data-lnr-drop="${q}">Remove<span class="sr-only"> <span>the rule</span> ${lnrName(w.name)}</span></button></li>`;
  }

  /** The networks that events may lie on, and that routes are loaded into. */
  const lnrBase = d => d.networks.filter(n => n.kind !== "derived").map(n => lnrChoice(n, "New network"));

  function lnrDrawEvent(e, i) {
    const d = lnr.draft, at = `lnr-event-${e.key}`, p = `events.${i}`, there = e.layerId != null || !!e.kept, off = there ? " disabled" : "", tied = there ? ` aria-describedby="${at}-fixed"` : "", on = d.networks.find(n => n.key === e.network), over = d.networks.some(n => n.kind === "derived" && n.from === e.network);
    return `<fieldset id="${at}" tabindex="-1">${lnrLegend(e, "New event layer")}
      <div class="untpair">${lnrField(`${at}-name`, "Name of the layer", lnrText(`${at}-name`, `${p}.name`, e.name, ` maxlength="60" aria-describedby="${at}-name-hint"`), "For example Speed limits or Accidents.")}
        ${lnrField(`${at}-network`, "Network", lnrPick(`${at}-network`, `${p}.network`, lnrBase(d), e.network, `${off}${tied} data-lnr-again`))}
        ${lnrField(`${at}-isLine`, "An event is", lnrPick(`${at}-isLine`, `${p}.isLine`, [["true", "A stretch of a route"], ["false", "A point on a route"]], e.isLine, `${off}${tied} data-lnr-again`))}</div>
      ${there ? `<p class="hint" id="${at}-fixed">The network and the shape are set when the layer is made. To change them, remove the layer and add another.</p>` : ""}
      ${lnrMore(at, `
        ${on?.kind === "lines" && e.isLine ? lnrTick(`${at}-spans`, `${p}.spans`, e.spans, "An event may run over several routes of a line") : ""}
        ${lnrTick(`${at}-storesRouteName`, `${p}.storesRouteName`, e.storesRouteName, "Keep the route's name with each event")}
        ${lnrTick(`${at}-hasStation`, `${p}.hasStation`, e.hasStation, "Keep stations, such as 12+50")}
        ${over ? lnrTick(`${at}-hasDerived`, `${p}.hasDerived`, e.hasDerived, "Keep the measure on the derived network too") : ""}
        ${lnrField(`${at}-referentUnit`, "Distances from a reference point", lnrPick(`${at}-referentUnit`, `${p}.referentUnit`, [["", "Not kept"], ...LNR_UNITS], e.referentUnit, ` data-lnr-again aria-describedby="${at}-referentUnit-hint"`),
          "An event can then also say how far it is from an intersection, another event or a coordinate.")}
        <h5>What an event does when its route is edited</h5>
        <p class="hint">An event that stays in place gets a new measure. One that moves with its measure goes where that measure is now.</p>
        <div class="untpair lnrrules">${Object.entries(LNR_RULES).filter(([, rules]) => rules.length > 1 || e.referentUnit).map(([a, rules]) => lnrField(`${at}-rule-${a}`, LNR_AFTER[a], lnrPick(`${at}-rule-${a}`, `${p}.rules.${a}`,
          [...rules, ...(e.referentUnit ? ["HonorReferentLocation"] : [])].map(r => [r, LNR_DOES[r]]), e.rules[a] || rules[0]))).join("")}</div>`)}
      ${lnrDrop(p, "Remove this layer", e)}</fieldset>`;
  }

  function lnrDrawMeeting(m, i) {
    const s = lnr, d = s.draft, at = `lnr-meet-${m.key}`, p = `intersections.${i}`, on = d.networks.find(n => n.key === m.network);
    const others = [...d.networks.map(n => ({ network: n.key, layerId: null, one: n, fields: null })), ...lnrList(s.setup.otherLayers).filter(l => l.hasGlobalIds).map(l => ({ network: null, layerId: l.id, name: l.name, fields: l.fields }))];
    const has = o => m.with.findIndex(w => (o.network != null ? w.network === o.network : w.network == null && w.layerId === o.layerId));
    return `<fieldset id="${at}" tabindex="-1">${lnrLegend(m, "New intersection layer")}
      <div class="untpair">${lnrField(`${at}-name`, "Name of the layer", lnrText(`${at}-name`, `${p}.name`, m.name, ` maxlength="60"`))}
        ${lnrField(`${at}-network`, "Routes of", lnrPick(`${at}-network`, `${p}.network`, d.networks.map(n => lnrChoice(n, "New network")), m.network, " data-lnr-again"))}
        ${lnrField(`${at}-routeField`, "Named by", lnrPick(`${at}-routeField`, `${p}.routeField`, [["routename", "The route's name"], ["routeid", "The route's ID"], ...(on?.kind === "lines" ? [["linename", "The line's name"]] : [])], m.routeField))}</div>
      <div role="group" aria-labelledby="${at}-with"><p id="${at}-with">Crossed with</p>
        ${others.map((o, j) => { const k = has(o); return `<div class="lnrwith"><label class="check"><input type="checkbox" id="${at}-with-${j}" data-lnr-with="${i}" data-network="${o.network ?? ""}" data-layer="${o.layerId ?? ""}"${k >= 0 ? " checked" : ""}> ${o.one ? lnrCalled(o.one, "New network") : lnrName(o.name)}</label>
          ${k >= 0 && o.fields ? lnrField(`${at}-field-${j}`, "Field with its name", lnrPick(`${at}-field-${j}`, `${p}.with.${k}.nameField`, [["", "None"], ...o.fields.map(f => [f.name, f.alias || f.name, true])], m.with[k].nameField)) : ""}</div>`; }).join("")}</div>
      ${lnrDrop(p, "Remove this layer", m)}</fieldset>`;
  }

  /** Takes what the form holds into the set-up. */
  function lnrTake() {
    const d = lnr.draft;
    for (const c of $("lnrBody").querySelectorAll("[data-lnr-set]")) {
      const path = c.dataset.lnrSet.split("."), last = path.pop();
      const at = path.reduce((o, k) => o?.[k], d);
      if (!at) continue;
      at[last] = c.type === "checkbox" ? c.checked : ["from", "network", "event"].includes(last) ? (c.value === "" ? null : Number(c.value)) : ["isLine", "greater", "numeric"].includes(last) ? c.value === "true" : c.value;
    }
    for (const m of $("lnrBody").querySelectorAll("details[data-lnr-more]")) if (m.open) lnr.open.add(m.dataset.lnrMore); else lnr.open.delete(m.dataset.lnrMore);
    // An event layer and a derived network cannot stay on a network that changed its kind.
    const base = lnrBase(d).map(b => b[0]);
    for (const e of d.events) if (!base.includes(e.network)) e.network = base[0] ?? null;
    return d;
  }

  function lnrFault(at, say) {
    const field = $(at);
    for (let box = field?.closest("details"); box; box = box.parentElement?.closest("details")) box.open = true;
    if (field && /INPUT|SELECT/.test(field.tagName)) { field.setAttribute("aria-invalid", "true"); field.setAttribute("aria-describedby", `${(field.getAttribute("aria-describedby") || "").replace(/\s*lnrSays/, "")} lnrSays`.trim()); }
    field?.focus();
    lnrSay(say, true);
  }

  /** A field that is being corrected no longer has the sentence about it. */
  function lnrMend(field) {
    if (!field.getAttribute("aria-invalid")) return;
    field.removeAttribute("aria-invalid");
    const left = (field.getAttribute("aria-describedby") || "").replace(/\s*lnrSays/, "").trim();
    if (left) field.setAttribute("aria-describedby", left); else field.removeAttribute("aria-describedby");
    lnrSay("");
  }

  async function lnrSave(button) {
    const state = lnr, d = lnrTake(), before = !!state.setup.definition, needs = lnrNeedsWkid(state), wrong = lnrWrong(d, needs);
    if (wrong) { lnrFault(wrong.at, wrong.say); return; }
    if (needs && LNR_MERCATOR.has(Number(d.wkid)) && (!await askServerConfirm({ title: "Set up routes in Web Mercator?", body: LNR_MERCATOR_SAYS, action: "Set up all the same", danger: false }) || lnr !== state)) {
      if (lnr === state) $("lnr-wkid")?.focus();
      return;
    }
    const gone = lnrGone(state.setup.definition, d);
    if (gone.length && (!await askServerConfirm({ title: "Save with fewer networks or layers?", body: `These leave linear referencing: ${gone.join(", ")}. Their layers and features stay in the service, and no longer follow the routes.`, action: "Save" }) || lnr !== state)) return;
    if (!await lnrDo(button, before ? "Saving the set-up…" : "Setting up linear referencing…", async at => {
      // A refusal about the coordinate system belongs to its field.
      try { await lnrApi(lnrAdmin(at), { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(lnrSend(d, needs)) }); }
      catch (e) { if (needs && /coordinate system/.test(e.message || "")) e.lnrField = "lnr-wkid"; throw e; }
    }, before ? "The set-up is saved." : "Linear referencing is set up.")) return;
    if (lnr) lnr.made = true;
    lnrReadState();
    await lnrMain(before ? "The set-up is saved." : () => (lnr.networks.some(n => n.now) ? "Linear referencing is set up." : "Linear referencing is set up. Add routes to it."), before ? "lnrChange" : "lnrAddRoutes");
  }

  // --------------------------------------------------------------------------------------------- loading routes and events

  /** Tables that a system keeps for its own work, which are nobody's data. */
  const LNR_KEPT = /_(Centerline_Sequence|Calibration_Points|Redlines|LRS_Edit_Log)$/i;

  /** The layers that rows can be taken from: every one that its owner has or that is shared with them. */
  async function lnrSources(button, fit) {
    const state = lnr;
    let layers = [];
    if (!await lnrDo(button, "Loading your layers…", async at => {
      const own = new Set([at.centerlines, ...at.networks.map(n => n.layer), ...at.events.map(e => e.layer), ...at.meetings.map(m => m.layer)]);
      const listed = await lnrApi("/content/layers");
      layers = [...lnrList(listed.mine), ...lnrList(listed.shared)]
        .filter(l => l.service && !LNR_KEPT.test(l.name || "") && fit(l.geometry || "") && !(l.service === lnrService(at) && own.has(l.layerId)))
        .map(l => ({ from: l.service, layer: l.layerId, name: l.title || l.name }))
        .sort((a, b) => (b.from === lnrService(at)) - (a.from === lnrService(at)) || a.from.localeCompare(b.from) || a.name.localeCompare(b.name));
    }) || lnr !== state) return null;
    return layers;
  }

  const lnrSource = (label, layers, hint) => lnrField("lnr-from", label, `<select id="lnr-from" aria-describedby="lnr-from-hint"><option value="">Choose a layer</option>${layers.map((l, i) => `${l.from !== layers[i - 1]?.from ? `${i ? "</optgroup>" : ""}<optgroup label="${h(l.from)}" translate="no">` : ""}<option value="${i}" translate="no">${h(l.name)}</option>`).join("")}${layers.length ? "</optgroup>" : ""}</select>`, layers.length ? hint : "You have no such layer. Add one to Content first.");

  async function lnrAddRoutes(button) {
    const layers = await lnrSources(button, g => /LineString/.test(g));
    if (!layers) return;
    const s = lnr, into = s.networks.filter(n => !n.derived);
    s.layers = layers;
    s.byHand = {};
    lnrPageOf("routes", "Add routes", `
      <p class="hint">Each line becomes a route. A copy of the line is kept as its centreline.</p>
      ${lnrField("lnr-into", "Network", `<select id="lnr-into">${lnrOptions(into.map(n => [n.layer, n.name, true]), (into.find(n => !n.now) || into[0]).layer)}</select>`)}
      ${lnrSource("Lines", layers, "One feature for each route.")}
      <div id="lnrFields"></div><div id="lnrSaid"></div>`, `<button type="button" class="primary" id="lnrStart" data-lnr-act>Add routes</button>`);
  }

  async function lnrAddEvents(button) {
    const layers = await lnrSources(button, () => true);
    if (!layers) return;
    const s = lnr;
    s.layers = layers;
    s.byHand = {};
    lnrPageOf("events", "Add events", `
      <p class="hint">The server places each row on its route by the measures it has. The shape that a layer has is not used.</p>
      ${lnrField("lnr-into", "Event layer", `<select id="lnr-into">${lnrOptions(s.events.map(e => [e.layer, e.name, true]), (s.events.find(e => !e.now) || s.events[0]).layer)}</select>`)}
      ${lnrSource("Layer or table", layers, "One row for each event, with the ID of its route.")}
      <div id="lnrFields"></div><div id="lnrSaid"></div>`, `<button type="button" class="primary" id="lnrStart" data-lnr-act>Add events</button>`);
  }

  /** The fields that are asked for, once it is known from where and into what. */
  async function lnrDrawFields() {
    const s = lnr, box = $("lnrFields"), l = s.layers[Number($("lnr-from").value)], page = s.page;
    $("lnrSaid").innerHTML = "";
    if ($("lnr-from").value === "" || !l) { box.innerHTML = ""; return; }
    const key = `${$("lnr-into").value}|${$("lnr-from").value}`;
    if (s.doc?.of !== l) {
      box.innerHTML = `<p class="hint">Loading the fields…</p>`;
      try {
        const doc = await lnrAsk(`/rest/services/${l.from.split("/").map(encodeURIComponent).join("/")}/FeatureServer/${l.layer}?f=json`);
        s.doc = { of: l, fields: lnrList(doc.fields).filter(f => !/Geometry/.test(f.type || "")), hasM: !!doc.hasM };
      } catch (e) {
        // The way to try again stands where the fields would have been.
        if (lnr === s && s.page === page && key === `${$("lnr-into").value}|${$("lnr-from").value}`) {
          box.innerHTML = `<p class="bad-inline">The fields could not be loaded.</p><div class="row"><button type="button" id="lnrFieldsAgain">Try again</button></div>`;
          lnrSay(e.message || String(e), true);
        }
        return;
      }
    }
    if (lnr !== s || s.page !== page || key !== `${$("lnr-into").value}|${$("lnr-from").value}`) return;
    const fields = s.doc.fields, numbers = fields.filter(f => /Integer|Double|Single|OID/.test(f.type)), dates = fields.filter(f => /Date/.test(f.type));
    const unit = lnrUnit((page === "routes" ? s.networks.find(x => x.layer === Number($("lnr-into").value)) : s.events.find(x => x.layer === Number($("lnr-into").value))?.network)?.unit)[1];
    const inUnit = `<span>The network is measured in:</span> <span>${unit}</span>`;
    const pick = (id, label, of, guess, none = "None", hint = "") => lnrField(`lnr-f-${id}`, label, `<select id="lnr-f-${id}"${hint ? ` aria-describedby="lnr-f-${id}-hint"` : ""}>${lnrOptions([["", none], ...of.map(f => [f.name, f.alias || f.name, true])], guess)}</select>`, hint);
    const when = `<div class="untpair">${pick("fromDate", "Field with the start date", dates, lnrGuess(dates, "fromdate", "startdate", "effectivedate"), "No start date")}${pick("toDate", "Field with the end date", dates, lnrGuess(dates, "todate", "enddate", "retiredate"), "Still in use")}</div>`;
    if (page === "routes") {
      const n = s.networks.find(x => x.layer === Number($("lnr-into").value));
      box.innerHTML = `
        ${n.parts.length ? `<div class="untpair">${n.parts.map((p, i) => pick(`part${i}`, `<span>Field for</span> ${lnrName(p)}`, fields, lnrGuess(fields, p), "Choose a field")).join("")}</div>`
          : n.makes ? `<p class="untwarn">This network makes its own route IDs. The IDs in your layer are not kept, and events cannot name a route by them.</p>` : pick("routeId", "Field with the route's ID", fields, lnrGuess(fields, "routeid", "route", "roadid", "lrsid"), "Choose a field")}
        ${pick("routeName", "Field with the route's name", fields, lnrGuess(fields, "routename", "name", "roadname", "streetname"))}
        ${n.lines ? `<div class="untpair">${pick("lineName", "Field with the line's name", fields, lnrGuess(fields, "linename", "line"), "Choose a field")}${pick("lineOrder", "Field with the place on the line", numbers, lnrGuess(numbers, "lineorder", "engineeringorder"), "In the order they are loaded")}</div>` : ""}
        ${when}
        ${lnrField("lnr-measures", "Measures", `<select id="lnr-measures" aria-describedby="lnr-measures-hint">${lnrOptions([["geometryLength", "From 0 to the line's length"], ...(s.doc.hasM ? [["mOnRoute", "Those that the lines have"]] : []), ["attributeFields", "From two fields"], ["none", "None yet"]], s.doc.hasM ? "mOnRoute" : "geometryLength")}</select>`, inUnit)}
        <div class="untpair" id="lnrRange" hidden>${pick("fromMeasure", "Field with the first measure", numbers, lnrGuess(numbers, "frommeasure", "beginmeasure", "startmeasure", "bmp"), "Choose a field")}${pick("toMeasure", "Field with the last measure", numbers, lnrGuess(numbers, "tomeasure", "endmeasure", "emp"), "Choose a field")}</div>
        ${n.makes ? "" : lnrField("lnr-same", "A route whose ID is there already", `<select id="lnr-same">${lnrOptions([["add", "Leave the new one out"], ["retireByRouteId", "End the old one when the new one begins"], ["replaceByRouteId", "Replace the old one and its history"]], "add")}</select>`)}`;
      lnrKeepChoices(s);
      return;
    }
    const e = s.events.find(x => x.layer === Number($("lnr-into").value));
    const extra = lnrExtra(e, fields);
    box.innerHTML = `
      ${e.network?.makes ? `<p class="untwarn">This network makes its own route IDs. An event finds its route only by the ID that the server made.</p>` : ""}
      ${pick("routeId", "Field with the route's ID", fields, lnrGuess(fields, "routeid", "route", "roadid", "lrsid"), "Choose a field")}
      ${e.line ? `<div class="untpair">${pick("fromMeasure", "Field with the first measure", numbers, lnrGuess(numbers, "frommeasure", "beginmeasure", "startmeasure", "bmp"), "Choose a field")}${pick("toMeasure", "Field with the last measure", numbers, lnrGuess(numbers, "tomeasure", "endmeasure", "emp"), "Choose a field")}</div><p class="hint" id="lnrInUnit">${inUnit}</p>`
        : pick("measure", "Field with the measure", numbers, lnrGuess(numbers, "measure", "milepost", "km", "mp"), "Choose a field", inUnit)}
      ${e.line && e.fields.some(f => f.name === "torouteid") ? pick("toRouteId", "Field with the ID of the route it ends on", fields, lnrGuess(fields, "torouteid"), "The same route") : ""}
      ${pick("eventId", "Field with the event's ID", fields, lnrGuess(fields, "eventid"), "The server makes one")}
      ${when}
      ${lnrField("lnr-same", "Events that are there already", `<select id="lnr-same"></select>`)}
      ${extra.length ? `<p class="hint"><span>These fields are filled in too, because the layer has them under the same names:</span> <span translate="no">${h(extra.map(x => x.alias || x.name).join(", "))}</span></p>` : ""}`;
    lnrKeepChoices(s);
    lnrSameEvents(e);
    if (s.byHand["lnr-same"] !== undefined) lnrChoose("lnr-same", s.byHand["lnr-same"]);
    for (const id of ["fromMeasure", "toMeasure"]) $(`lnr-f-${id}`)?.setAttribute("aria-describedby", "lnrInUnit");
  }

  /** Chooses a value that a list has; one that it no longer has is left. */
  function lnrChoose(id, value) {
    const at = $(id);
    if (at && [...at.options].some(o => o.value === value)) at.value = value;
  }

  /** What somebody chose by hand stays when the fields are drawn again for another layer. */
  function lnrKeepChoices(s) {
    for (const [id, value] of Object.entries(s.byHand)) lnrChoose(id, value);
    if ($("lnrRange")) $("lnrRange").hidden = $("lnr-measures").value !== "attributeFields";
  }

  /** What may become of the events that are there: those about the same ID only where the rows have one. */
  function lnrSameEvents(e) {
    const same = $("lnr-same"), now = same.value, ids = !!$("lnr-f-eventId").value;
    same.innerHTML = lnrOptions([["add", "Keep them"], ...(e.line ? [["retireOverlaps", "End those that a new one covers"]] : []),
      ...(ids ? [["retireByEventId", "End those with the same ID"], ["replaceByEventId", "Replace those with the same ID"]] : [])], "add");
    lnrChoose("lnr-same", now);
  }

  /** The event layer's own fields that the source has under the same names. */
  function lnrExtra(e, fields) {
    const kept = /^(objectid|globalid|routeid|routename|torouteid|toroutename|fromdate|todate|eventid|measure|frommeasure|tomeasure|locerror|created_.*|last_edited_.*|derived.*|shape.*)$/i;
    return fields.filter(f => !kept.test(f.name) && e.fields.some(x => x.name.toLowerCase() === f.name.toLowerCase() && x.editable !== false));
  }

  async function lnrStart(button) {
    const s = lnr, l = s.layers[Number($("lnr-from").value)], routes = s.page === "routes", into = Number($("lnr-into").value);
    if ($("lnr-from").value === "" || !l) { lnrFault("lnr-from", routes ? "Choose the lines to make routes of." : "Choose the layer or table with the events."); return; }
    if (!$("lnr-f-fromDate")) { if ($("lnrFieldsAgain")) void lnrDrawFields(); lnrSay("Wait until the fields are loaded."); return; }
    const value = id => $(`lnr-f-${id}`)?.value || "", form = { source: JSON.stringify({ service: l.from, layer: l.layer }) }, map = [];
    const needed = (id, target) => { if ($(`lnr-f-${id}`) && !value(id)) { lnrFault(`lnr-f-${id}`, "Choose the field."); return false; } if (target && value(id)) map.push({ sourceField: value(id), targetField: target }); return true; };
    const maybe = (id, target) => { if (value(id)) map.push({ sourceField: value(id), targetField: target }); };
    let operation;
    if (routes) {
      const n = s.networks.find(x => x.layer === into);
      for (const [i, p] of n.parts.entries()) if (!needed(`part${i}`, p)) return;
      if (!needed("routeId", "routeid") || !needed("lineName", "linename")) return;
      maybe("routeName", "routename"); maybe("lineOrder", "lineorder"); maybe("fromDate", "fromdate"); maybe("toDate", "todate");
      form.measures = $("lnr-measures").value;
      if (form.measures === "attributeFields") {
        if (!needed("fromMeasure") || !needed("toMeasure")) return;
        form.fromMeasureFieldName = value("fromMeasure"); form.toMeasureFieldName = value("toMeasure");
      }
      form.allowPartialLoading = "true";
      operation = `/networkLayers/${into}/appendRoutes`;
    } else {
      const e = s.events.find(x => x.layer === into);
      if (!needed("routeId", "routeid") || !needed("measure", "measure") || !needed("fromMeasure", "frommeasure") || !needed("toMeasure", "tomeasure")) return;
      if (e.fields.some(f => f.name === "torouteid")) map.push({ sourceField: value("toRouteId") || value("routeId"), targetField: "torouteid" });
      maybe("eventId", "eventid"); maybe("fromDate", "fromdate"); maybe("toDate", "todate");
      for (const f of lnrExtra(e, s.doc.fields)) map.push({ sourceField: f.name, targetField: e.fields.find(x => x.name.toLowerCase() === f.name.toLowerCase()).name });
      if (!value("eventId")) form.generateEventIdGuid = "true";
      operation = `/eventLayers/${into}/appendEvents`;
    }
    if ($("lnr-same") && $("lnr-same").value !== "add") {
      if (/^replace/.test($("lnr-same").value) && (!await askServerConfirm({ title: routes ? "Replace routes?" : "Replace events?", body: routes ? "The routes that have the same IDs are deleted with their history." : "The events that have the same IDs are deleted with their history.", action: "Replace" }) || lnr !== s)) return;
      form.loadType = $("lnr-same").value;
    }
    form.fieldMap = JSON.stringify(map);
    let said = [], result = {};
    if (!await lnrDo(button, routes ? "Adding the routes…" : "Adding the events…", async at => { ({ said, result } = await lnrJob(at, operation, form)); at.touched = false; }, routes ? "The routes were added." : "The events were added.")) return;
    const count = Number(said[0]?.match(/\d+/)?.[0] || 0), notes = said.slice(1), placed = Number(result.placedEvents || 0);
    const sum = routes ? (count === 1 ? "1 route was added." : `${num(count)} routes were added.`) : (count === 1 ? "1 event was added." : `${num(count)} events were added.`);
    const found = !placed ? "" : placed === 1 ? "1 event that waited for its route is on the map now." : `${num(placed)} events that waited for their route are on the map now.`;
    if (lnr !== s || (s.page !== "routes" && s.page !== "events")) return;
    s.touched = false;
    if (!notes.length) { await lnrMain([sum, found].filter(Boolean).map(lnrWord).join(" "), routes && !s.events.length ? "lnrFind" : routes ? "lnrAddEvents" : "lnrFind"); return; }
    // Something was left out or not placed: it is said here in the place of the form, before the page with the numbers.
    const nowhere = (result.noRoute || 0) + (result.noMatch || 0), partly = result.partialMatch || 0, all = Math.max(result.issueCount || 0, notes.length);
    const lines = [
      found,
      nowhere ? (nowhere === count ? "None of them has a place on the map." : nowhere === 1 ? "1 of them has no place on the map." : `${num(nowhere)} of them have no place on the map.`) : "",
      partly ? (partly === 1 ? "1 of them is only partly on its route." : `${num(partly)} of them are only partly on their route.`) : ""].filter(Boolean);
    const what = [
      result.noRoute ? "No such route: check the field with the route's ID, or add the route." : "",
      result.noMatch ? "Not within the measures: the route is there, but its measures do not reach the event. Check the unit and the field with the measure." : "",
      partly ? "Only partly on the route: the event is drawn where the route has its measures." : ""].filter(Boolean);
    $("lnrBody").innerHTML = `<div class="untwarn" id="lnrNotes" tabindex="-1"><p><b>${h(sum)}</b>${lines.map(x => ` <b>${h(x)}</b>`).join("")}</p>
      ${what.length ? `<ul>${what.map(x => `<li>${h(x)}</li>`).join("")}</ul>` : ""}</div>
      <h4>What to look at</h4>
      ${all > notes.length ? `<p class="hint">${h(`The first ${num(notes.length)} of ${num(all)} are listed.`)}</p>` : ""}
      ${result.issues && (all > notes.length || notes.some(n => n.includes("…"))) ? `<div class="row"><button type="button" id="lnrIssues">Download the full list</button></div>` : ""}
      <ul class="lnrnotes">${notes.map(n => `<li><span>${h(n)}</span></li>`).join("")}</ul>`;
    s.issues = result.issues;
    s.byHand = {};
    $("lnrBody").scrollTop = 0;
    const next = routes && s.events.length && count > 0;
    $("lnrActions").innerHTML = `<button type="button" id="${routes ? "lnrAddRoutes" : "lnrAddEvents"}" data-lnr-act>${routes ? "Add more routes" : "Add more events"}</button>
      ${next ? `<button type="button" id="lnrAddEvents" data-lnr-act>Add events</button>` : ""} <button type="button" class="primary" id="lnrBack" data-lnr-act>Done</button>`;
    lnrSay([sum, ...lines].map(lnrWord).join(" "), false, true);
    $("lnrNotes").focus();
  }

  /** Every row that needs a look, as the server wrote it. */
  async function lnrIssues(button) {
    const state = lnr, from = new URL(state.issues, location.href);
    await lnrDo(button, "Downloading the list…", async () => {
      const answer = await fetch(from.pathname + from.search, { headers: typeof token !== "undefined" && token ? { Authorization: `Bearer ${token}` } : {} });
      if (!answer.ok) throw new Error("The list could not be downloaded. The server keeps it for an hour.");
      const url = URL.createObjectURL(await answer.blob()), link = Object.assign(document.createElement("a"), { href: url, download: "linear-referencing.txt" });
      document.body.append(link);
      link.click();
      link.remove();
      setTimeout(() => URL.revokeObjectURL(url), 10_000);
    });
  }

  // ------------------------------------------------------------------------------------------------------------ listening

  /** Whether what was typed may go: true at once where nothing was. */
  const lnrMayLeave = async () => !lnr?.touched || lnr.page === "find" || await askServerConfirm({ title: "Leave without saving?", body: "What you filled in is lost.", action: "Leave" });

  async function lnrBack() {
    const state = lnr, from = state.page;
    if (!await lnrMayLeave() || lnr !== state) return;
    $("lnrBody").innerHTML = `<p class="hint">Loading the routes…</p>`;
    $("lnrActions").innerHTML = "";
    await lnrMain("", { routes: "lnrAddRoutes", events: "lnrAddEvents", find: "lnrFind" }[from] || (state.setup?.definition ? "lnrChange" : "lnrSetUp"));
  }

  async function lnrClose() {
    const state = lnr;
    if (await lnrMayLeave() && lnr === state) $("lnrDialog").close();
  }

  /** Adds one to a list of the set-up and goes to it. */
  function lnrGrow(list, one, focus, say) {
    lnrTake();
    list(lnr.draft).push(one);
    lnr.touched = true;
    lnrDrawSetup(focus);
    if (say) lnrSay(say);
  }

  function lnrShrink(path) {
    const d = lnrTake(), steps = path.split("."), i = Number(steps.pop()), list = steps.reduce((o, k) => o[k], d), [gone] = list.splice(i, 1);
    lnr.touched = true;
    let focus = "lnrNetworksHead";
    if (path.startsWith("networks") && steps.length === 1) {
      const base = lnrBase(d)[0]?.[0] ?? null;
      for (const n of d.networks) if (n.from === gone.key) n.from = null;
      for (const e of d.events) if (e.network === gone.key) e.network = base;
      for (const m of d.intersections) { if (m.network === gone.key) m.network = d.networks[0]?.key ?? null; m.with = m.with.filter(w => w.network !== gone.key); }
    } else if (steps[0] === "events") {
      for (const n of d.networks) for (const w of n.dominance) if (w.event === gone.key) w.event = null;
      focus = "lnrEventsHead";
    } else if (steps[0] === "intersections") focus = "lnrMeetingsHead";
    else focus = `lnr-net-${d.networks[Number(steps[1])].key}-${steps[2] === "parts" ? "addPart" : "addWin"}`;
    lnrDrawSetup(focus);
    lnrSay(gone.name?.trim() ? `Removed: ${gone.name.trim()}. Nothing changes until you save.` : "Removed. Nothing changes until you save.");
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("button") : null;
    if (!t) return;
    if (t.dataset.lnrOpen !== undefined) { lnrOpen(t); return; }
    if (t.id === "lnrClose") { lnrClose(); return; }
    if (!lnr || !t.closest("#lnrDialog") || (t.getAttribute("aria-disabled") === "true" && !lnrWork())) return;
    if (lnrWork()) { lnrSay(`${lnrWord("Wait until this is over:")} ${lnrWord(lnrWork())}`); return; }
    if (t.dataset.lnrCross) { lnrCross(t); return; }
    if (t.dataset.lnrDrop) { lnrShrink(t.dataset.lnrDrop); return; }
    if (t.dataset.lnrAdd) {
      const [, i, list] = t.dataset.lnrAdd.split("."), n = lnrTake().networks[Number(i)], many = n[list].length;
      lnrGrow(d => d.networks[Number(i)][list], list === "parts" ? lnrNewPart() : lnrNewWin(), `lnr-net-${n.key}-${list === "parts" ? "part" : "win"}-${many}-name`);
      return;
    }
    ({
      lnrSetUp, lnrChange: lnrSetUp, lnrSave, lnrBack, lnrFollow, lnrRemove, lnrFind, lnrSeek, lnrAddRoutes, lnrAddEvents, lnrStart, lnrIssues, lnrAgain: () => lnrMain(), lnrFieldsAgain: () => { $("lnr-from").focus(); lnrSay(""); void lnrDrawFields(); },
      lnrAddNetwork: () => { const n = lnrNewNetwork(); lnrGrow(d => d.networks, n, `lnr-net-${n.key}-name`); },
      lnrAddEvent: () => {
        const base = lnrBase(lnrTake())[0];
        const e = lnrNewEvent(base?.[0] ?? null);
        lnrGrow(d => d.events, e, `lnr-event-${e.key}-name`);
      },
      lnrAddMeeting: () => { const m = lnrNewMeeting(lnrTake().networks[0].key); lnrGrow(d => d.intersections, m, `lnr-meet-${m.key}-name`); },
    })[t.id]?.(t);
  });

  document.addEventListener("change", event => {
    const t = event.target;
    if (!lnr || !(t instanceof Element) || !t.closest("#lnrDialog")) return;
    // Choosing a layer to load from is no work that could be lost; a field that was changed is.
    if (t.id !== "lnr-from" && t.id !== "lnr-into") lnr.touched = true;
    if (t.closest("#lnrFields")) lnr.byHand[t.id] = t.value;
    if (t.dataset.lnrWith !== undefined) {
      const m = lnrTake().intersections[Number(t.dataset.lnrWith)], network = t.dataset.network === "" ? null : Number(t.dataset.network), layerId = t.dataset.layer === "" ? null : Number(t.dataset.layer);
      m.with = m.with.filter(w => (network !== null ? w.network !== network : w.network != null || w.layerId !== layerId));
      if (t.checked) m.with.push({ network, layerId, nameField: network !== null ? "routename" : "", separator: " & " });
      lnrDrawSetup(t.id);
    } else if (t.dataset.lnrAgain !== undefined) { lnrTake(); lnrDrawSetup(t.id); }
    else if (t.id === "lnr-from" || t.id === "lnr-into") void lnrDrawFields();
    else if (/^(networks|events|intersections)\.\d+\.name$/.test(t.dataset.lnrSet || "")) { const [list, i] = t.dataset.lnrSet.split("."); lnrRename(lnrTake()[list][Number(i)]); }
    else if (t.id === "lnr-f-eventId") lnrSameEvents(lnr.events.find(x => x.layer === Number($("lnr-into").value)));
    else if (t.id === "lnr-measures") $("lnrRange").hidden = t.value !== "attributeFields";
    else if (t.id === "lnr-find-net") void lnrFindNetwork();
    lnrMend(t);
  });

  document.addEventListener("input", event => {
    const t = event.target;
    if (!lnr || !(t instanceof Element) || !t.closest("#lnrDialog")) return;
    if (t.id !== "lnr-from" && t.id !== "lnr-into") lnr.touched = true;
    // A place that was found is of the route and the measure that were asked.
    if (/^lnr-find-/.test(t.id) && $("lnrFound").innerHTML) { $("lnrFound").innerHTML = ""; lnrSay(""); }
    if (t.id === "lnr-wkid") $("lnrMercator").hidden = !LNR_MERCATOR.has(Number(t.value));
    lnrMend(t);
  });

  document.addEventListener("keydown", event => {
    if (event.key === "Enter" && lnr?.page === "find" && event.target instanceof HTMLInputElement && event.target.closest("#lnrBody")) { event.preventDefault(); $("lnrSeek")?.click(); }
  });

  document.addEventListener("DOMContentLoaded", () => {
    $("lnrDialog")?.addEventListener("cancel", event => { if (lnr?.touched && lnr.page !== "find") { event.preventDefault(); lnrClose(); } });
    $("lnrDialog")?.addEventListener("close", () => {
      const going = lnrGoing();
      // Only what changes something goes on; a list that was being read is of no use to a dialog that is closed.
      if (going?.over) toast(`${lnr.title}: ${lnrWord(going.saying)} ${lnrWord("You can go on working; it does not stop.")}`, "info");
      const made = lnr?.made;
      lnr = null;
      if (lnrReturn?.isConnected) lnrReturn.focus(); else document.querySelector("[data-lnr-open]")?.focus();
      lnrReturn = null;
      // The page behind shows the layers there were: it is read again, and its button takes the focus when it is drawn.
      if (made && typeof serviceLayersMade === "function") { lnrRefocus = Date.now() + 8000; serviceLayersMade(); }
    });
  });

  root.lnrDraw = lnrDraw;
  root.lnrLook = lnrLook;
  root.lnrSaid = LNR_SAID;
})(typeof globalThis !== "undefined" ? globalThis : this);
