/*
  Branch versions of a hosted feature service — ADR-369 §5.10. Two things in one file:

  1. Settings › Feature layer › Versions: whether the service keeps versions, and the button that changes it.
  2. The Versions dialog: what versions there are, a new one, and one version's page — its changes, reconcile, the
     conflicts and what is done about each, post, its name and who may use it, and delete.

  Everything but the switch goes through `VersionManagementServer`, the door ArcGIS Pro uses; nothing here is a second way
  to do any of it. What reads or edits a version there holds a session, so this page holds one while a version's page is
  open: a reader's at first, a writer's from Reconcile on. A person has one session in a version at a time, and a new one
  ends the old one with what it had not saved. So where the same person has the version open elsewhere, this page says so
  and takes no session until they end that one themselves.

  Its own file, and every name in it starts with `bvs`: Studio's classic scripts share one namespace. It uses console.js's
  `$`, `h`, `api`, `num`, `serviceItem`, `serviceDoc`, `signedInAs` and `askServerConfirm`.
*/
(function (root) {
  "use strict";

  /** `owner.name` in its two parts. A version's name holds no full stop; an account's may. */
  function bvsParts(qualified) {
    const at = String(qualified || "").lastIndexOf(".");
    return at < 0 ? { owner: "", name: String(qualified || "") } : { owner: qualified.slice(0, at), name: qualified.slice(at + 1) };
  }

  const bvsSame = (a, b) => String(a || "").replace(/[{}]/g, "").toLowerCase() === String(b || "").replace(/[{}]/g, "").toLowerCase();

  /**
   * Who has a version open, from the lock list: `own` is this page's session, `mineElsewhere` the same person's in another
   * program or window, `others` everybody else's.
   */
  function bvsLocks(locks, guid, me, session) {
    const here = (locks || []).filter(l => bvsSame(l.versionGuid, guid));
    const mine = here.filter(l => String(l.lockOwner).toLowerCase() === String(me).toLowerCase());
    return {
      own: mine.find(l => l.sessionId && bvsSame(l.sessionId, session)) || null,
      mineElsewhere: mine.find(l => !l.sessionId || !bvsSame(l.sessionId, session)) || null,
      others: here.filter(l => !mine.includes(l)),
    };
  }

  /** The three lists the server answers, as one, each conflict with its layer, its feature's id and its kind. */
  function bvsConflicts(answer, idFieldOf) {
    const all = [];
    for (const of of answer?.conflicts || []) {
      for (const [list, kind] of [["updateUpdateConflicts", "both"], ["updateDeleteConflicts", "deletedThere"], ["deleteUpdateConflicts", "deletedHere"]]) {
        for (const one of of[list] || []) {
          const any = one.branchVersion || one.defaultVersion || one.ancestorVersion;
          const field = idFieldOf(of.layerId);
          const attributes = any?.attributes || {};
          const key = Object.keys(attributes).find(k => k.toLowerCase() === String(field).toLowerCase());
          const c = { layer: of.layerId, kind, id: attributes[key], here: one.branchVersion || null, there: one.defaultVersion || null,
            before: one.ancestorVersion || null, done: !!one.isInspected };
          // One reviewed before this page was opened says which side it has by what it holds now.
          c.taken = c.done && (kind === "deletedThere" ? !c.here : kind === "deletedHere" ? !!c.here : !!c.here && !!c.there && bvsAlike(c.here, c.there));
          all.push(c);
        }
      }
    }
    return all;
  }

  const bvsEqual = (a, b) => JSON.stringify(a ?? null) === JSON.stringify(b ?? null);

  /** Whether two features hold the same, but for the fields a server stamps on every edit. */
  function bvsAlike(a, b) {
    const own = f => Object.entries(f.attributes || {}).filter(([k]) => !/^(last_edited|created|edit(or|date)|creat(or|iondate))/i.test(k)).sort(([x], [y]) => (x < y ? -1 : 1));
    return bvsEqual(own(a), own(b)) && bvsEqual(a.geometry, b.geometry);
  }

  /** The fields a conflict is about: those whose value differs between the two versions, or every one with a value where one is gone. */
  function bvsRows(conflict, fields) {
    const of = (feature, name) => feature?.attributes?.[name];
    return fields.filter(f => !/OID|Geometry/.test(f.type || "") && f.editable !== false).filter(f => {
      const here = of(conflict.here, f.name), there = of(conflict.there, f.name), before = of(conflict.before, f.name);
      return conflict.here && conflict.there ? !bvsEqual(here, there)
        : !bvsEqual(conflict.here ? here : there, before);
    }).map(f => ({ field: f, before: of(conflict.before, f.name), there: of(conflict.there, f.name), here: of(conflict.here, f.name) }));
  }

  /** Whether the shape is part of a conflict. */
  const bvsShapeDiffers = c => (c.here && c.there ? !bvsEqual(c.here.geometry, c.there.geometry)
    : !bvsEqual((c.here || c.there)?.geometry, c.before?.geometry));

  /** What takes the default version's side of some conflicts of one layer: edits in the version, and rows to bring back. */
  function bvsTakeDefault(conflicts, fields, idField) {
    const editable = new Set(fields.filter(f => f.editable !== false && !/OID|Geometry/.test(f.type || "")).map(f => f.name));
    return {
      updates: conflicts.filter(c => c.kind === "both").map(c => ({
        attributes: { ...Object.fromEntries(Object.entries(c.there.attributes).filter(([k]) => editable.has(k))), [idField]: c.id },
        ...("geometry" in c.there ? { geometry: c.there.geometry } : {}),
      })),
      deletes: conflicts.filter(c => c.kind === "deletedThere").map(c => c.id),
      restores: conflicts.filter(c => c.kind === "deletedHere").map(c => c.id),
    };
  }

  /** What gives a version its own side back after the default's was used: the edits that put it there again. */
  function bvsTakeBack(c, fields, idField) {
    if (c.kind === "deletedHere") return { updates: [], deletes: [c.id] };
    const editable = new Set(fields.filter(f => f.editable !== false && !/OID|Geometry/.test(f.type || "")).map(f => f.name));
    return { deletes: [], updates: [{
      attributes: { ...Object.fromEntries(Object.entries(c.here.attributes).filter(([k]) => editable.has(k))), [idField]: c.id },
      ...("geometry" in c.here ? { geometry: c.here.geometry } : {}),
    }] };
  }

  /** Every coordinate pair of an Esri JSON geometry, in its parts. */
  function bvsPaths(g) {
    if (!g) return [];
    if (typeof g.x === "number") return [[[g.x, g.y]]];
    if (g.points) return g.points.map(p => [p]);
    return g.rings || g.paths || [];
  }

  /** The box around several geometries, a little larger than they are; null where there are none. */
  function bvsBox(shapes) {
    const all = shapes.flatMap(bvsPaths).flat();
    if (all.length === 0) return null;
    let [x1, y1, x2, y2] = [Infinity, Infinity, -Infinity, -Infinity];
    for (const [x, y] of all) { x1 = Math.min(x1, x); y1 = Math.min(y1, y); x2 = Math.max(x2, x); y2 = Math.max(y2, y); }
    const size = Math.max(x2 - x1, y2 - y1) || 1;
    return { x: (x1 + x2) / 2 - size * 0.6, y: (y1 + y2) / 2 - size * 0.6, size: size * 1.2 };
  }

  const pure = { bvsParts, bvsSame, bvsLocks, bvsConflicts, bvsRows, bvsShapeDiffers, bvsTakeDefault, bvsTakeBack, bvsPaths, bvsBox };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }
  root.GraticulaVersions = pure;

  const $ = id => document.getElementById(id);

  /** The server's sentences this page shows, so that each has its translation. */
  const BVS_SAID = [
    "'{0}' is being edited by '{1}'.",
    "'{0}' was reconciled by '{1}' and is waiting to be posted.",
    "'{0}' is in use by '{1}', so it was not deleted.",
    "'{0}' has '{1}' open, so it cannot be reconciled now.",
    "'{0}' is editing the default version, so nothing can be posted to it now.",
    "You already have a version called '{0}'.",
    "'{0}' already has a version called '{1}'.",
    "There is no member '{0}'.",
    "A version's name has 1 to 62 characters, without a full stop, a semicolon or a quote.",
    "A version's description has at most 64 characters.",
    "The version '{0}' does not exist, or you may not see it.",
    "You may read '{0}' but not edit it, so you cannot make or edit a version of it.",
  ];

  const BVS_ACCESS = [
    ["private", "Private", "Only the owner sees it."],
    ["protected", "Protected", "Others can see it. Only the owner edits it."],
    ["public", "Public", "Everyone who can edit this layer can edit it."],
    ["hidden", "Hidden", "Only the owner sees it, and it is left out of lists."],
  ];
  const bvsAccessWord = key => (BVS_ACCESS.find(a => a[0] === key) || BVS_ACCESS[0])[1];

  const BVS_FACT = `<dt>Versions</dt><dd><button type="button" class="linkbtn" data-bvs-open>Open versions</button></dd>`;

  const bvsWhen = ms => (ms ? new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" }) : "—");

  // --------------------------------------------------------------------------------------------- the switch in Settings

  /** The service the switch was last drawn for, and whether a change is on its way. */
  let bvsService = null;
  let bvsSwitching = false;

  const bvsPath = s => (s.folder ? `${encodeURIComponent(s.folder)}/` : "") + encodeURIComponent(s.name);
  const bvsUrl = (s, face = "VersionManagementServer") => `/rest/services/${bvsPath(s)}/${face}`;

  /** The server's code for a session that no longer stands: it ran out, or its owner ended it. */
  const BVS_NO_SESSION = 1303;

  async function bvsAsk(url, form) {
    let answer;
    try {
      answer = await api(url, form && {
        method: "POST",
        headers: { "Content-Type": "application/x-www-form-urlencoded" },
        body: new URLSearchParams({ ...form, f: "json" }),
      });
    } catch (e) {
      if (e.body?.error?.extendedCode === BVS_NO_SESSION) {
        if (bvs?.at) bvs.at.ended = true;
        throw new Error("Your session in this version ended.");
      }
      // The title says whose version it is; a sentence about it says its name alone.
      if (!e.status && e instanceof TypeError) throw new Error("The server could not be reached.");
      const whole = bvs?.at?.versionName;
      throw whole && String(e.message).includes(whole) ? new Error(e.message.replaceAll(whole, bvsParts(whole).name)) : e;
    }
    if (answer?.error) throw new Error(answer.error.message || "The server refused it.");
    return answer;
  }

  /** A line in a live region that is already on the page, emptied first so the same sentence twice is said twice. */
  function bvsSayIn(id, message, bad = false) {
    const line = $(id);
    if (!line) return;
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) setTimeout(() => { if ($(id) === line) line.textContent = message; }, 30);
  }

  function bvsDraw(box, service) {
    if (!box) return;
    bvsService = { name: service.name, folder: service.folder || "" };
    bvsSwitching = false;
    box.innerHTML = `
      <h4 id="bvsHead">Versions</h4>
      <div class="setting"><span class="q">Status:</span>
        <span class="val" id="bvsState">reading…</span>
        <span class="bvsbuttons"><button type="button" class="tiny" id="bvsToggle" aria-describedby="bvsState" hidden>Turn on</button>
        <button type="button" class="tiny" data-bvs-open hidden>Open versions</button></span></div>
      <p class="hint">A version is a separate copy of this service's layers to edit in, for example for a planned project. Others do not
        see its edits until you post them to the default version, the one everyone uses. ArcGIS Pro works with these versions
        as branch versions. Edits in Map Viewer and on Data go to the default version. Every layer keeps its edit history while this is on.</p>
      <p class="hint" id="bvsSettingSays" role="status" aria-live="polite"></p>`;
    bvsReadSwitch();
  }

  async function bvsReadSwitch() {
    const s = bvsService;
    try {
      const doc = await bvsAsk(`${bvsUrl(s, "FeatureServer")}?f=json`);
      if (bvsService !== s || !$("bvsState")) return null;
      const on = !!doc.hasBranchVersionedData;
      $("bvsState").textContent = on ? "On" : "Off";
      const button = $("bvsToggle");
      button.hidden = false;
      button.textContent = on ? "Turn off" : "Turn on";
      button.setAttribute("aria-label", on ? "Turn off versions" : "Turn on versions");
      button.dataset.on = on ? "1" : "0";
      document.querySelector("#bvsBox [data-bvs-open]").hidden = !on;
      return on;
    } catch (e) {
      if (bvsService === s && $("bvsState")) $("bvsState").textContent = `Could not be read: ${e.message || e}`;
      return null;
    }
  }

  /** The Versions row among the service's facts, which has to follow the switch without the page being drawn again. */
  function bvsFact(on) {
    const list = $("svcFacts"), there = list?.querySelector("dd:has(> [data-bvs-open])");
    if (on && list && !there) list.insertAdjacentHTML("beforeend", BVS_FACT);
    if (!on && there) { there.previousElementSibling?.remove(); there.remove(); }
  }

  async function bvsToggle(button) {
    if (bvsSwitching || !bvsService) return;
    const s = bvsService;
    const want = button.dataset.on !== "1";
    bvsSwitching = true;
    button.setAttribute("aria-disabled", "true");
    try {
      let discard = false;
      if (!want) {
        const many = ((await bvsAsk(`${bvsUrl(s)}/versionInfos?includeHidden=true&f=json`)).versions || []).length - 1;
        if (many > 0) {
          discard = await askServerConfirm({
            title: "Turn off versions?",
            body: many === 1 ? "The service has 1 version. It is deleted, with every edit in it that was not posted. This cannot be undone."
              : `The service has ${num(many)} versions. They are deleted, with every edit in them that was not posted. This cannot be undone.`,
            action: "Delete versions and turn off",
          });
          if (!discard) return;
        }
      }
      bvsSayIn("bvsSettingSays", want ? "Turning versions on…" : "Turning versions off…");
      await api(`/admin/services/${encodeURIComponent(s.name)}/versioning?folder=${encodeURIComponent(s.folder)}`, {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: want, discard }),
      });
      if (bvsService !== s) return;
      // Turning it on starts each layer's history, which Keep history below shows: read again, not left saying Off.
      if (typeof root.fillLayerStewardship === "function") root.fillLayerStewardship();
      if (typeof serviceDoc !== "undefined" && serviceDoc) serviceDoc.hasBranchVersionedData = want;
      bvsFact(want);
      const on = await bvsReadSwitch();
      if (on !== null) bvsSayIn("bvsSettingSays", on ? "Versions are on." : "Versions are off.");
    } catch (e) {
      if (bvsService === s) bvsSayIn("bvsSettingSays", `Not changed: ${e.message || e}`, true);
    } finally {
      bvsSwitching = false;
      $("bvsToggle")?.removeAttribute("aria-disabled");
    }
  }

  // ------------------------------------------------------------------------------------------------------- the dialog

  /** How many conflicts are drawn at a time. */
  const BVS_PAGE = 25;

  /** What the dialog shows: the service, its layers, and the version whose page is open with this page's session in it. */
  let bvs = null;
  let bvsReturn = null;
  let bvsBusyNow = false;
  /** Set while a post is on its way: the dialog stays open for what it answers, since it cannot be undone. */
  let bvsPosting = false;

  const bvsSay = (message, bad) => bvsSayIn("bvsSays", message, bad);

  /** This tab's session in one version, kept over a reload so that its lock is found again rather than waited for. */
  function bvsSession(guid) {
    const key = `bvs-session-${guid}`;
    let id = null;
    try { id = sessionStorage.getItem(key); } catch { /* no storage */ }
    if (!id) {
      id = crypto.randomUUID ? crypto.randomUUID()
        : "10000000-1000-4000-8000-100000000000".replace(/[018]/g, c => (c ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> c / 4).toString(16));
      try { sessionStorage.setItem(key, id); } catch { /* no storage */ }
    }
    return id;
  }

  const bvsOf = (operation, form = {}) => bvsAsk(`${bvsUrl(bvs)}/versions/${bvs.at.versionGuid.replace(/[{}]/g, "")}${operation}`,
    { sessionId: bvs.at.session, ...form });

  /** Runs one piece of work: a second press does nothing, the pressed button keeps the focus, and a refusal is said. */
  async function bvsDo(button, saying, work) {
    if (bvsBusyNow) return false;
    bvsBusyNow = true;
    const state = bvs;
    button?.setAttribute("aria-disabled", "true");
    if (saying) bvsSay(saying);
    try {
      await work();
      return true;
    } catch (e) {
      if (bvs === state && bvs) {
        if (bvs.at?.ended) bvsEnded();
        bvsSay(e.message || String(e), true);
      }
      return false;
    } finally {
      bvsBusyNow = false;
      button?.removeAttribute("aria-disabled");
    }
  }

  /** A session that ended somewhere else takes its actions with it, and offers a new one. */
  function bvsEnded() {
    const at = bvs.at;
    at.reading = at.writing = at.canPost = false;
    bvsDrawVersion();
    $("bvsAgain")?.focus();
  }

  async function bvsOpen(from) {
    const item = typeof serviceItem === "undefined" ? null : serviceItem;
    if (!item) return;
    bvsReturn = from;
    bvs = { name: item.bare, folder: item.folder || "", manages: item.manages !== false, layers: new Map(), at: null };
    $("bvsBody").innerHTML = `<p class="hint">Loading the versions…</p>`;
    $("bvsFoot").innerHTML = `<p class="hint fill" id="bvsSays" role="status" aria-live="polite"></p><span id="bvsActions"></span>`;
    $("bvsTitle").textContent = "Versions";
    if (!$("bvsDialog").open) $("bvsDialog").showModal();
    $("bvsTitle").focus();
    await bvsList();
  }

  /** Every version the reader may see. `focus` is the version to come back to, or nothing for the title. */
  async function bvsList(focus = null, say = "") {
    const state = bvs;
    state.at = null;
    try {
      const [infos, locks, face, doc] = await Promise.all([
        bvsAsk(`${bvsUrl(state)}/versionInfos?includeHidden=true&f=json`),
        bvsAsk(`${bvsUrl(state)}/lockInfos?includeHiddenVersions=true&f=json`),
        bvsAsk(`${bvsUrl(state)}?f=json`),
        state.layers.size ? null : bvsAsk(`${bvsUrl(state, "FeatureServer")}?f=json`),
      ]);
      if (bvs !== state) return;
      for (const l of [...(doc?.layers || []), ...(doc?.tables || [])]) state.layers.set(l.id, { name: l.name, doc: null });
      state.versions = infos.versions || [];
      state.locks = locks.locks || [];
      state.edits = face.userMayEdit !== false;
    } catch (e) {
      if (bvs !== state) return;
      $("bvsTitle").textContent = "Versions";
      $("bvsBody").innerHTML = `<p>The versions could not be read.</p>`;
      $("bvsActions").innerHTML = `<button type="button" id="bvsListAgain">Try again</button>`;
      bvsSay(e.message || String(e), true);
      $("bvsListAgain").focus();
      return;
    }

    const named = state.versions.filter(v => v.versionName !== "sde.DEFAULT");
    $("bvsTitle").textContent = "Versions";
    $("bvsBody").innerHTML = `
      <p class="hint">Everyone uses the default version. Edits in another version reach it only when that version is posted.</p>
      ${state.edits ? "" : `<p>You can view the versions. To make or edit one, you need edit access to the service.</p>`}
      ${named.length === 0 ? `<p id="bvsNone">There are no other versions yet.</p>` : `<ul class="bvslist">${named.map(v => {
        const { owner, name } = bvsParts(v.versionName);
        const held = state.locks.find(l => bvsSame(l.versionGuid, v.versionGuid) && l.lockType === "write");
        return `<li><button type="button" class="linkbtn bvsname" data-bvs-version="${h(v.versionGuid)}"><bdi translate="no">${h(name)}</bdi></button>
          <span class="bvsmeta"><span><span>Owner:</span> <bdi translate="no">${h(owner)}</bdi></span>
            <span>${h(bvsAccessWord(v.access))}</span>
            <span><span>Changed:</span> <bdi>${h(bvsWhen(v.modifiedDate))}</bdi></span>
            ${held ? `<span><span>Being edited by:</span> <bdi translate="no">${h(held.lockOwner)}</bdi></span>` : ""}</span>
          ${v.description ? `<span class="bvsmeta" translate="no"><bdi>${h(v.description)}</bdi></span>` : ""}</li>`;
      }).join("")}</ul>`}
      ${bvsForPro(state)}`;
    $("bvsActions").innerHTML = state.edits ? `<button type="button" class="primary" id="bvsNew">Create version</button>` : "";
    bvsSay(say);
    const back = focus && [...document.querySelectorAll("[data-bvs-version]")].find(b => bvsSame(b.dataset.bvsVersion, focus));
    (back || $("bvsTitle")).focus();
  }

  /** The address Pro looks for versions on: it does not on one in the hosted folder (ADR-369 §5.11). */
  function bvsForPro(s) {
    if (s.folder.toLowerCase() !== "hosted") return "";
    const url = `${location.origin}/arcgis/rest/services/hosted-versioned/${encodeURIComponent(s.name)}/FeatureServer`;
    return `<h3 class="bvspro" id="bvsProHead">In ArcGIS Pro</h3>
      <p class="hint">Add the service from the portal, or by this address. At its other address, ArcGIS Pro shows only the default version.</p>
      <p class="bvsaddress"><bdi dir="ltr" translate="no">${h(url)}</bdi>
        <button type="button" class="tiny" data-copy="${h(url)}" aria-label="Copy the address for ArcGIS Pro">Copy</button></p>`;
  }

  const bvsForm = (v, prefix) => {
    const picked = v?.access || "private";
    return `
      <div class="stacked"><label for="${prefix}Name">Name</label>
        <input type="text" id="${prefix}Name" maxlength="62" value="${h(v ? bvsParts(v.versionName).name : "")}" autocomplete="off" spellcheck="false"></div>
      <div class="stacked"><label for="${prefix}About">Description (optional)</label>
        <input type="text" id="${prefix}About" maxlength="64" value="${h(v?.description || "")}" autocomplete="off"></div>
      <div class="stacked"><label for="${prefix}Access">Who can use it</label>
        <select id="${prefix}Access" aria-describedby="${prefix}AccessWhat">${BVS_ACCESS.map(([key, word]) =>
          `<option value="${key}"${key === picked ? " selected" : ""}>${h(word)}</option>`).join("")}</select>
        <span class="hint" id="${prefix}AccessWhat">${h(BVS_ACCESS.find(a => a[0] === picked)[2])}</span></div>`;
  };

  function bvsNewForm() {
    $("bvsTitle").textContent = "Create version";
    $("bvsBody").innerHTML = `<p class="hint">It starts as the default version is now.</p>${bvsForm(null, "bvsNew")}`;
    $("bvsActions").innerHTML = `<button type="button" class="ghost" id="bvsBack">Back</button>
      <button type="button" class="primary" id="bvsCreate">Create version</button>`;
    bvsSay("");
    $("bvsNewName").focus();
  }

  /** Marks the box a refusal is about and puts the focus there. */
  function bvsWrong(field, message) {
    field.setAttribute("aria-invalid", "true");
    const says = field.getAttribute("aria-describedby") || "";
    if (!says.includes("bvsSays")) field.setAttribute("aria-describedby", `${says} bvsSays`.trim());
    bvsSay(message, true);
    field.focus();
  }

  function bvsUnwrong(field) {
    const left = (field.getAttribute("aria-describedby") || "").replace(/\s*bvsSays/, "");
    if (left) field.setAttribute("aria-describedby", left); else field.removeAttribute("aria-describedby");
  }

  const bvsAboutName = message => /name|called/.test(message);

  async function bvsCreate(button) {
    const name = $("bvsNewName").value.trim();
    if (!name) { bvsWrong($("bvsNewName"), "Enter a name."); return; }
    let made = null;
    await bvsDo(button, "Creating the version…", async () => {
      try {
        made = (await bvsAsk(`${bvsUrl(bvs)}/create`, {
          versionName: name, description: $("bvsNewAbout").value.trim(), accessPermission: $("bvsNewAccess").value,
        })).versionInfo;
      } catch (e) {
        if (!bvsAboutName(e.message || "")) throw e;
        bvsWrong($("bvsNewName"), e.message);
      }
    });
    if (made && bvs) await bvsShow(made.versionGuid, "The version was created.");
  }

  // ------------------------------------------------------------------------------------------------- one version's page

  /** Reads one version and opens this page's session in it, unless the reader has it open somewhere else. */
  async function bvsShow(guid, say = "") {
    const state = bvs;
    const session = bvsSession(guid);
    $("bvsBody").innerHTML = `<p class="hint">Loading the version…</p>`;
    $("bvsActions").innerHTML = "";
    $("bvsTitle").focus();
    try {
      const at = `${bvsUrl(state)}/versions/${guid.replace(/[{}]/g, "")}`;
      const [info, locks] = await Promise.all([bvsAsk(`${at}?f=json`), bvsAsk(`${bvsUrl(state)}/lockInfos?includeHiddenVersions=true&f=json`)]);
      if (bvs !== state) return;
      const held = bvsLocks(locks.locks, guid, signedInAs, session);
      state.at = { ...info, session, held, writing: held.own?.lockType === "write", canPost: !!held.own?.canPost, reading: !!held.own,
        changes: null, conflicts: [], shown: BVS_PAGE };
      if (!held.mineElsewhere && !held.others.some(l => l.canPost)) await bvsReadIn(state);
    } catch (e) {
      if (bvs !== state) return;
      if (!state.at) { await bvsList(guid); bvsSay(e.message || String(e), true); return; }
      state.at.unread = e.message || String(e);
    }
    if (bvs !== state) return;
    bvsDrawVersion();
    if (state.at.unread) bvsSay(state.at.unread, true); else bvsSay(say);
    $("bvsTitle").focus();
  }

  /** The changes and the conflicts of the open version, under this page's session. */
  async function bvsReadIn(state) {
    const at = state.at;
    if (!at.reading) { await bvsOf("/startReading"); at.reading = true; }
    at.changes = (await bvsOf("/differences", { resultType: "objectIds" })).differences || [];
    if (bvs !== state || state.at !== at) return;
    const answer = at.hasConflicts ? await bvsOf("/conflicts") : { conflicts: [] };
    for (const of of answer.conflicts || []) await bvsLayerDoc(of.layerId);
    if (bvs !== state || state.at !== at) return;
    at.conflicts = bvsConflicts(answer, id => state.layers.get(id)?.doc?.objectIdField || "objectid");
  }

  async function bvsLayerDoc(id) {
    const layer = bvs.layers.get(id) || { name: String(id), doc: null };
    bvs.layers.set(id, layer);
    layer.doc ||= await bvsAsk(`${bvsUrl(bvs, "FeatureServer")}/${id}?f=json`);
    return layer.doc;
  }

  const bvsMine = at => bvs.manages || bvsParts(at.versionName).owner.toLowerCase() === String(signedInAs).toLowerCase();
  const bvsMayEdit = at => bvs.edits && (at.access === "public" || bvsMine(at));
  const bvsMany = at => at.changes?.reduce((sum, c) => sum + (c.inserts?.length || 0) + (c.updates?.length || 0) + (c.deletes?.length || 0), 0) || 0;
  /** Somebody else who edits the version, or who reconciled it and has not posted: nobody else's work goes in until then. */
  const bvsInTheWay = at => at.held.others.find(l => l.lockType === "write" || l.canPost);

  /** Who has the version open, or why it is not the reader's to edit, and the way out for whoever has one. */
  function bvsHeldMarkup(at) {
    const other = bvsInTheWay(at) || at.held.others[0], who = other && `<bdi translate="no">${h(other.lockOwner)}</bdi>`;
    const says = at.ended ? `<p>Your session in this version ended. Open the version again to go on.</p>`
      : at.held.mineElsewhere ? `<p>You have this version open in another program or window. End that session to work on it here.</p>`
      : other?.canPost ? `<p>${who} <span>reconciled this version and has not posted it yet. It opens for others after that.</span></p>`
      : other?.lockType === "write" ? `<p>${who} <span>is editing this version. You can reconcile when they finish.</span></p>`
      : other ? `<p><span>Also open by:</span> ${who}</p>`
      : !bvs.edits ? `<p>You can view this version. To edit it, you need edit access to the service.</p>`
      : !bvsMayEdit(at) ? `<p>Only its owner can edit this version.</p>` : "";
    const way = at.ended ? `<button type="button" id="bvsAgain">Open again</button>`
      : bvsMine(at) && (at.held.mineElsewhere || other)
        ? `<button type="button" id="bvsPurge">${at.held.mineElsewhere ? "End that session" : "End their session"}</button>` : "";
    return says ? `<div class="bvsheld">${says}${way}</div>` : "";
  }

  /** What was typed in Name and access and not saved, which the page being drawn again must not take. */
  function bvsTyped() {
    const box = document.querySelector("#bvsBody .bvssettings");
    return box && { open: box.open, values: [...box.querySelectorAll("input, select")].map(f => [f.id, f.value]) };
  }

  function bvsDrawVersion(typed = bvsTyped()) {
    const at = bvs.at;
    const { owner, name } = bvsParts(at.versionName);
    const mine = bvsMine(at), many = bvsMany(at), post = at.canPost && many > 0;
    $("bvsTitle").innerHTML = `<span>Version</span> <bdi translate="no">${h(name)}</bdi>`;
    $("bvsBody").innerHTML = `
      ${bvsHeldMarkup(at)}
      <dl class="bvsfacts"><div><dt>Owner</dt><dd><bdi translate="no">${h(owner)}</bdi></dd></div>
        <div><dt>Who can use it</dt><dd>${h(bvsAccessWord(at.access))}</dd></div>
        <div><dt>Created</dt><dd>${h(bvsWhen(at.creationDate))}</dd></div>
        <div><dt>Last reconciled</dt><dd>${at.reconcileDate ? h(bvsWhen(at.reconcileDate)) : "Never"}</dd></div></dl>
      ${at.unread ? `<p>The changes in this version could not be read.</p><button type="button" id="bvsReadAgain">Try again</button>` : ""}
      ${at.changes ? `<section aria-labelledby="bvsChangesHead"><h4 id="bvsChangesHead" tabindex="-1">Features edited in this version</h4>
        ${many === 0 ? `<p>No edits yet.</p>${bvsMayEdit(at) ? `<p class="hint">To edit in this version, add the layer to a map in ArcGIS Pro and change the layer's version to this
          one. Edits in Map Viewer and on Data go to the default version.</p>` : ""}` : `
        <table class="bvschanges"><thead><tr><th scope="col">Layer</th><th scope="col">Added</th><th scope="col">Changed</th><th scope="col">Deleted</th></tr></thead>
          <tbody>${at.changes.map(c => `<tr><th scope="row"><bdi translate="no">${h(bvs.layers.get(c.layerId)?.name ?? c.layerId)}</bdi></th>
            <td>${num(c.inserts?.length || 0)}</td><td>${num(c.updates?.length || 0)}</td><td>${num(c.deletes?.length || 0)}</td></tr>`).join("")}</tbody></table>`}
      </section>` : ""}
      ${at.reading && !at.unread && bvsMayEdit(at) && !bvsInTheWay(at) ? `<section aria-labelledby="bvsMergeHead"><h4 id="bvsMergeHead" tabindex="-1">Reconcile and post</h4>
        <p class="hint">Reconcile brings the default version's newer edits into this version. Then post sends this version's
          edits to the default version.</p>
        <div class="stacked"><label for="bvsDetect">A conflict is</label>
          <select id="bvsDetect"><option value="byObject">Same feature edited in both</option>
            <option value="byAttribute"${at.detect === "byAttribute" ? " selected" : ""}>Same field edited in both</option></select></div>
        <div class="row"><button type="button" id="bvsReconcile">Reconcile</button></div>
        ${many > 0 && !at.canPost ? `<p class="hint">You can post after you reconcile.</p>` : ""}</section>` : ""}
      ${mine ? `<details class="bvssettings"><summary>Name and access</summary><div>${bvsForm(at, "bvsAlter")}
        <div class="stacked"><label for="bvsAlterOwner">Owner</label>
          <input type="text" id="bvsAlterOwner" value="${h(owner)}" autocomplete="off" spellcheck="false"></div>
        <div class="row"><button type="button" id="bvsSave">Save</button></div></div></details>` : ""}
      <section id="bvsConflicts" aria-labelledby="bvsConflictsHead"${at.conflicts.length ? "" : " hidden"}></section>`;
    $("bvsActions").innerHTML = `${mine ? `<button type="button" class="ghost danger" id="bvsDelete">Delete version</button>` : ""}
      <button type="button" class="ghost" id="bvsBack">Back</button>
      ${post ? `<button type="button" class="primary" id="bvsPost">Post to the default version</button>` : ""}`;
    if (typed && mine) {
      document.querySelector("#bvsBody .bvssettings").open = typed.open;
      for (const [id, value] of typed.values) if ($(id)) $(id).value = value;
      $("bvsAlterAccessWhat").textContent = BVS_ACCESS.find(a => a[0] === $("bvsAlterAccess").value)[2];
    }
    bvsDrawConflicts();
  }

  const BVS_KINDS = {
    both: ["Edited in both versions", "Keep this version's", "Use the default's"],
    deletedThere: ["Edited here, deleted in the default version", "Keep the feature", "Delete it here too"],
    deletedHere: ["Deleted here, edited in the default version", "Leave it deleted", "Bring it back"],
  };

  /** A value as a person reads it: a coded value's name, a date as a date, and a dash where there is none. */
  function bvsValue(field, value, feature) {
    if (!feature) return `<span class="hint">No feature</span>`;
    if (value === null || value === undefined || value === "") return `<span class="hint">Empty</span>`;
    const coded = field.domain?.codedValues?.find(c => c.code === value);
    if (typeof value === "string" && value.length > 160) {
      return `<span class="bvslong"><bdi translate="no">${h(value)}</bdi></span><button type="button" class="linkbtn" data-bvs-all aria-expanded="false">Show all</button>`;
    }
    return `<bdi translate="no">${h(coded ? coded.name : /Date$/.test(field.type) ? bvsWhen(value) : typeof value === "number" ? value.toLocaleString(undefined, { maximumFractionDigits: 8 }) : value)}</bdi>`;
  }

  /** The shape in the default version, dashed, under the shape here. */
  function bvsShape(c) {
    const box = bvsBox([c.here?.geometry, c.there?.geometry]);
    if (!box) return "";
    const at = ([x, y]) => `${(((x - box.x) / box.size) * 100).toFixed(2)},${(100 - ((y - box.y) / box.size) * 100).toFixed(2)}`;
    const draw = (g, cls) => bvsPaths(g).map(path => (path.length === 1
      ? `<circle class="${cls}" cx="${at(path[0]).split(",")[0]}" cy="${at(path[0]).split(",")[1]}" r="4"/>`
      : `<path class="${cls}" d="M${path.map(at).join("L")}${g.rings ? "Z" : ""}"/>`)).join("");
    const point = [c.here, c.there].every(f => !f?.geometry || bvsPaths(f.geometry).every(path => path.length === 1)) ? " point" : "";
    return `<div class="bvsshape${point}"><svg viewBox="-6 -6 112 112" aria-hidden="true">${draw(c.there?.geometry, "there")}${draw(c.here?.geometry, "here")}</svg>
      <div><p>The shape differs.</p>${c.here?.geometry ? `<p class="hint"><span class="key here"></span><span>This version</span></p>` : ""}
        ${c.there?.geometry ? `<p class="hint"><span class="key there"></span><span>Default version</span></p>` : ""}</div></div>`;
  }

  /** What was chosen, in one line; null while nothing is. */
  function bvsOutcome(c) {
    if (!c.done) return null;
    return { both: ["Reviewed: this version's kept", "Reviewed: the default's used"],
      deletedThere: ["Reviewed: the feature kept", "Reviewed: deleted here too"],
      deletedHere: ["Reviewed: left deleted", "Reviewed: brought back"] }[c.kind][c.taken ? 1 : 0];
  }

  function bvsConflictMarkup(c, i) {
    const layer = bvs.layers.get(c.layer), doc = layer?.doc;
    const rows = bvsRows(c, doc?.fields || []);
    const [what, keep, take] = BVS_KINDS[c.kind];
    const shape = bvsShapeDiffers(c) ? bvsShape(c) : "";
    const label = `bvsC${i}`, outcome = bvsOutcome(c);
    const any = (c.here || c.there || c.before)?.attributes || {};
    const shown = doc?.displayField && doc.displayField !== doc.objectIdField ? any[doc.displayField] : null;
    const values = `${rows.length ? `<table aria-labelledby="${label}"><thead><tr><th scope="col">Field</th><th scope="col">Before</th><th scope="col">Default version</th><th scope="col">This version</th></tr></thead>
        <tbody>${rows.map(r => `<tr><th scope="row"><bdi translate="no">${h(r.field.alias || r.field.name)}</bdi></th><td>${bvsValue(r.field, r.before, c.before)}</td>
          <td>${bvsValue(r.field, r.there, c.there)}</td><td>${bvsValue(r.field, r.here, c.here)}</td></tr>`).join("")}</tbody></table>` : ""}
      ${shape}
      ${!rows.length && !shape ? `<p>Both versions have the same values now.</p>` : ""}`;
    const act = (word, text) => `<button type="button" class="tiny" data-bvs-${word}="${i}" aria-describedby="${label}">${h(text)}</button>`;
    return `<li class="bvsconflict" data-bvs-conflict="${i}">
      <h5 id="${label}" tabindex="-1"><span>Feature ${h(c.id)}</span> · <bdi translate="no">${h(layer?.name ?? c.layer)}</bdi>${
        shown !== null && shown !== undefined && shown !== "" ? ` <bdi class="bvsdisplay" translate="no">${h(String(shown).slice(0, 80))}</bdi>` : ""}</h5>
      <p class="hint">${h(what)}</p>
      ${outcome ? `<p class="bvsdone">${h(outcome)}</p><details class="bvswas"><summary>Show the values</summary>${values}</details>` : values}
      ${bvsMayEdit(bvs.at) && bvs.at.reading ? `<div class="row">${!c.done ? act("keep", keep) + act("take", take)
        : !c.taken ? act("take", take) : c.undoable ? act("undo", "Use this version's again") : ""}</div>` : ""}</li>`;
  }

  function bvsDrawConflicts() {
    const at = bvs.at, box = $("bvsConflicts");
    if (!box) return;
    box.hidden = at.conflicts.length === 0;
    if (box.hidden) { box.innerHTML = ""; return; }
    const left = at.conflicts.filter(c => !c.done).length;
    box.innerHTML = `<h4 id="bvsConflictsHead" tabindex="-1"><span>Conflicts</span> <span>${num(at.conflicts.length)}</span></h4>
      <p class="hint">This version's side is kept unless you choose the default's.</p>
      <p>${left === 0 ? "All are reviewed." : left === 1 ? "1 is not reviewed yet." : `${num(left)} are not reviewed yet.`}</p>
      ${bvsMayEdit(at) && at.reading && at.conflicts.length > 1 && left > 0 ? `<div class="row"><button type="button" class="tiny" id="bvsKeepAll">Keep this version's for all not reviewed</button>
        <button type="button" class="tiny" id="bvsTakeAll">Use the default's for all not reviewed</button></div>` : ""}
      <ol class="bvsconflicts">${at.conflicts.slice(0, at.shown).map(bvsConflictMarkup).join("")}</ol>
      ${at.conflicts.length > at.shown ? `<button type="button" id="bvsMore">Show more conflicts</button>` : ""}`;
  }

  /** Makes this page's session a writer, which reconcile, post and choosing the default's side all need. */
  async function bvsWrite() {
    const at = bvs.at;
    if (at.writing) return;
    await bvsOf("/startEditing");
    at.writing = true;
  }

  async function bvsReconcile(button) {
    const state = bvs, at = bvs.at;
    at.detect = $("bvsDetect").value;
    let answer = null;
    await bvsDo(button, "Reconciling…", async () => {
      await bvsWrite();
      answer = await bvsOf("/reconcile", { conflictDetection: at.detect, abortIfConflicts: "false", withPost: "false" });
      at.hasConflicts = answer.hasConflicts;
      at.canPost = true;
      at.reconcileDate = answer.moment;
      await bvsReadIn(state);
      at.held.mineElsewhere = null;
    });
    if (!answer || bvs !== state || state.at !== at) return;
    bvsDrawVersion();
    const many = at.conflicts.length;
    bvsSay(!$("bvsPost") ? "Reconciled. This version has no edits to post." : many === 0 ? "Reconciled, with no conflicts. You can post it now."
      : many === 1 ? "Reconciled, with 1 conflict. Review it, then post." : `Reconciled, with ${num(many)} conflicts. Review them, then post.`);
    (many === 0 ? $("bvsPost") || $("bvsReconcile") : $("bvsConflictsHead")).focus();
  }

  /** Marks conflicts as reviewed, after the default's side was written into the version where that was the choice. */
  async function bvsSettle(button, chosen, take) {
    if (bvsBusyNow) return;
    const state = bvs, at = bvs.at;
    const lone = chosen.length === 1;
    // One can be given back while the page is open, but not many at once, nor a feature that is deleted here too.
    if (take && (!lone || chosen[0].kind === "deletedThere")) {
      const go = await askServerConfirm(lone ? {
        title: "Delete the feature here too?", body: "This version's edits to it are lost. This cannot be undone.", action: "Delete feature",
      } : {
        title: `Use the default's for ${num(chosen.length)} conflicts?`,
        body: "This version's edits to these features are replaced, in the conflicts not shown yet too. This cannot be undone.",
        action: "Use the default's",
      });
      if (!go || bvs !== state || state.at !== at) return;
    }
    const done = await bvsDo(button, take ? "Taking the default's side…" : "Keeping this version's side…", async () => {
      await bvsWrite();
      for (const layer of new Set(chosen.map(c => c.layer))) {
        const some = chosen.filter(c => c.layer === layer);
        const doc = state.layers.get(layer).doc;
        if (take) {
          const { updates, deletes, restores } = bvsTakeDefault(some.filter(c => !c.taken), doc.fields || [], doc.objectIdField);
          if (restores.length) await bvsOf("/restoreRows", { rows: JSON.stringify([{ layerId: layer, objectIds: restores }]) });
          await bvsApply(state, at, layer, updates, deletes);
        }
        await bvsOf("/inspectConflicts", { conflicts: JSON.stringify([{ layerId: layer, features: some.map(c => ({ objectId: c.id })) }]) });
        for (const c of some) {
          c.done = true;
          if (take) { c.taken = true; c.undoable = lone && c.kind !== "deletedThere"; }
        }
      }
      if (take) at.changes = (await bvsOf("/differences", { resultType: "objectIds" })).differences || [];
    });
    if (!done || bvs !== state || state.at !== at) return;
    const scroll = $("bvsBody").scrollTop;
    bvsDrawVersion();
    $("bvsBody").scrollTop = scroll;
    const left = at.conflicts.filter(c => !c.done).length;
    bvsSay(left === 0 ? (at.canPost ? "All conflicts are reviewed. You can post the version now." : "All conflicts are reviewed. Reconcile again, then post.") : left === 1 ? "1 conflict is not reviewed yet." : `${num(left)} conflicts are not reviewed yet.`);
    const after = at.conflicts.indexOf(chosen[chosen.length - 1]);
    const next = at.conflicts.findIndex((c, i) => i > after && i < at.shown && !c.done);
    const to = next >= 0 ? next : at.conflicts.findIndex((c, i) => i < at.shown && !c.done);
    if (to >= 0) $(`bvsC${to}`).focus();
    else ((left === 0 && $("bvsPost")) || $("bvsMore") || $("bvsReconcile") || $("bvsTitle")).focus();
  }

  /** Gives one feature this version's side again, after the default's was used for it on this page. */
  async function bvsUndo(button, i) {
    const state = bvs, at = bvs.at, c = at.conflicts[i];
    const done = await bvsDo(button, "Using this version's again…", async () => {
      await bvsWrite();
      const doc = state.layers.get(c.layer).doc;
      const { updates, deletes } = bvsTakeBack(c, doc.fields || [], doc.objectIdField);
      await bvsApply(state, at, c.layer, updates, deletes);
      c.taken = c.undoable = false;
      at.changes = (await bvsOf("/differences", { resultType: "objectIds" })).differences || [];
    });
    if (!done || bvs !== state || state.at !== at) return;
    const scroll = $("bvsBody").scrollTop;
    bvsDrawVersion();
    $("bvsBody").scrollTop = scroll;
    bvsSay("This version's side is used again.");
    $(`bvsC${i}`).focus();
  }

  async function bvsApply(state, at, layer, updates, deletes) {
    if (!updates.length && !deletes.length) return;
    const answer = await bvsAsk(`${bvsUrl(state, "FeatureServer")}/${layer}/applyEdits`, {
      gdbVersion: at.versionName, sessionId: at.session, rollbackOnFailure: "true",
      ...(updates.length ? { updates: JSON.stringify(updates) } : {}), ...(deletes.length ? { deletes: deletes.join(",") } : {}),
    });
    const failed = [...(answer.updateResults || []), ...(answer.deleteResults || [])].find(r => !r.success);
    if (failed) throw new Error(failed.error?.description || "The server refused it.");
  }

  async function bvsPost(button) {
    if (bvsBusyNow) return;
    const state = bvs, at = bvs.at;
    const left = at.conflicts.filter(c => !c.done).length;
    const go = await askServerConfirm({
      title: "Post to the default version?",
      body: left === 0 ? "Everyone who uses this service sees these edits at once. This cannot be undone."
        : left === 1 ? "1 conflict is not reviewed. This version's side is posted for it. Everyone who uses this service sees these edits at once. This cannot be undone."
          : `${num(left)} conflicts are not reviewed. This version's side is posted for them. Everyone who uses this service sees these edits at once. This cannot be undone.`,
      action: "Post", danger: false,
    });
    if (!go || bvs !== state || state.at !== at) return;
    const done = await bvsDo(button, "Posting…", async () => {
      bvsPosting = true;
      try { await bvsOf("/post"); } finally { bvsPosting = false; }
      at.canPost = false;
      at.hasConflicts = false;
      await bvsReadIn(state);
    });
    if (!done || bvs !== state || state.at !== at) return;
    bvsDrawVersion();
    bvsSay("Posted. The default version has these edits now.");
    $("bvsChangesHead").focus();
  }

  async function bvsSave(button) {
    const at = bvs.at, name = $("bvsAlterName").value.trim(), owner = $("bvsAlterOwner").value.trim();
    if (!name) { bvsWrong($("bvsAlterName"), "Enter a name."); return; }
    if (!owner) { bvsWrong($("bvsAlterOwner"), "Enter a member's name."); return; }
    const guid = at.versionGuid;
    let wrong = false;
    const done = await bvsDo(button, "Saving…", async () => {
      try {
        await bvsOf("/alter", { versionName: name, description: $("bvsAlterAbout").value.trim(), accessPermission: $("bvsAlterAccess").value, ownerName: owner });
      } catch (e) {
        if (!bvsAboutName(e.message || "") && !/member/.test(e.message || "")) throw e;
        wrong = true;
        bvsWrong($(/no member/.test(e.message) ? "bvsAlterOwner" : "bvsAlterName"), e.message);
      }
    });
    if (!done || wrong || !bvs) return;
    // Given to somebody else, it may not be the reader's to see any more.
    try {
      const info = await bvsAsk(`${bvsUrl(bvs)}/versions/${guid.replace(/[{}]/g, "")}?f=json`);
      Object.assign(at, info);
      bvsDrawVersion(null);
      const settings = document.querySelector("#bvsBody .bvssettings");
      if (settings) { settings.open = true; $("bvsSave").focus(); } else $("bvsTitle").focus();
      bvsSay("Saved.");
    } catch {
      await bvsList(null, "Saved.");
    }
  }

  async function bvsDelete(button) {
    if (bvsBusyNow) return;
    const state = bvs, at = bvs.at;
    const many = bvsMany(at);
    const go = await askServerConfirm({
      title: "Delete this version?",
      body: many > 0 ? "Its edits that were not posted are lost. This cannot be undone." : "The default version does not change. This cannot be undone.",
      action: "Delete version",
    });
    if (!go || bvs !== state || state.at !== at) return;
    const done = await bvsDo(button, "Deleting the version…", async () => {
      await bvsAsk(`${bvsUrl(state)}/delete`, { versionName: at.versionName, sessionId: at.session });
      at.reading = at.writing = false;
    });
    if (done && bvs === state) await bvsList(null, "The version was deleted.");
  }

  async function bvsPurge(button) {
    if (bvsBusyNow) return;
    const state = bvs, at = bvs.at;
    const go = await askServerConfirm({
      title: at.held.mineElsewhere ? "End your other session?" : "End their session?",
      body: "Edits that were not saved in it are lost.",
      action: "End session",
    });
    if (!go || bvs !== state || state.at !== at) return;
    const done = await bvsDo(button, "Ending the session…", async () => {
      await bvsAsk(`${bvsUrl(state)}/purgeLock`, { versionName: at.versionName });
      at.reading = at.writing = false;
    });
    if (done && bvs === state) await bvsShow(at.versionGuid, "The session was ended.");
  }

  /** Ends this page's session in the version, keeping what was chosen in it. `last` is a page going away. */
  async function bvsLeave(state, last = false) {
    const at = state?.at;
    if (!at || !(at.reading || at.writing)) return;
    const { writing, session } = at;
    at.reading = at.writing = at.canPost = false;
    const base = `${bvsUrl(state)}/versions/${at.versionGuid.replace(/[{}]/g, "")}`;
    if (last) {
      // Asked with the page's own cookie or token as `api` sends it; the browser lets it finish after the page is gone.
      api(`${base}/${writing ? "stopEditing" : "stopReading"}`, {
        method: "POST", keepalive: true, headers: { "Content-Type": "application/x-www-form-urlencoded" },
        body: new URLSearchParams({ sessionId: session, saveEdits: "true", f: "json" }),
      }).catch(() => {});
      return;
    }
    try {
      if (writing) await bvsAsk(`${base}/stopEditing`, { sessionId: session, saveEdits: "true" });
      await bvsAsk(`${base}/stopReading`, { sessionId: session });
    } catch { /* the lock runs out by itself */ }
  }

  async function bvsBack() {
    if (bvsBusyNow) return;
    const state = bvs, guid = state.at?.versionGuid || null;
    await bvsLeave(state);
    if (bvs === state) await bvsList(guid);
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("button") : null;
    if (!t) return;
    if (t.id === "bvsToggle") { bvsToggle(t); return; }
    if (t.dataset.bvsOpen !== undefined) { bvsOpen(t); return; }
    if (t.id === "bvsClose") { if (!bvsPosting) $("bvsDialog").close(); return; }
    if (!bvs || !t.closest("#bvsDialog") || t.getAttribute("aria-disabled") === "true") return;
    if (t.dataset.bvsVersion) { if (!bvsBusyNow) bvsShow(t.dataset.bvsVersion); return; }
    if (t.dataset.bvsKeep) { bvsSettle(t, [bvs.at.conflicts[+t.dataset.bvsKeep]], false); return; }
    if (t.dataset.bvsTake) { bvsSettle(t, [bvs.at.conflicts[+t.dataset.bvsTake]], true); return; }
    if (t.dataset.bvsUndo) { bvsUndo(t, +t.dataset.bvsUndo); return; }
    if (t.dataset.bvsAll !== undefined) {
      const open = t.previousElementSibling.classList.toggle("whole");
      t.setAttribute("aria-expanded", String(open));
      t.textContent = open ? "Show less" : "Show all";
      return;
    }
    const all = () => bvs.at.conflicts.filter(c => !c.done);
    ({
      bvsNew: bvsNewForm, bvsBack, bvsCreate, bvsReconcile, bvsPost, bvsSave, bvsDelete, bvsPurge,
      bvsListAgain: () => bvsList(), bvsAgain: () => bvsShow(bvs.at.versionGuid), bvsReadAgain: () => bvsShow(bvs.at.versionGuid),
      bvsKeepAll: b => bvsSettle(b, all(), false), bvsTakeAll: b => bvsSettle(b, all(), true),
      bvsMore: () => { const first = bvs.at.shown; bvs.at.shown += BVS_PAGE; bvsDrawConflicts(); $(`bvsC${first}`)?.focus(); },
    })[t.id]?.(t);
  });

  document.addEventListener("input", event => {
    const t = event.target;
    if (!(t instanceof Element) || !t.closest("#bvsDialog")) return;
    if (t.getAttribute("aria-invalid")) { t.removeAttribute("aria-invalid"); bvsUnwrong(t); bvsSay(""); }
    const what = /Access$/.test(t.id) && $(t.id + "What");
    if (what) what.textContent = BVS_ACCESS.find(a => a[0] === t.value)[2];
  });

  document.addEventListener("keydown", event => {
    // A browser lets a second Escape past a `cancel` that was refused, so the key itself is stopped while a post is away.
    if (event.key === "Escape" && bvsPosting) { event.preventDefault(); return; }
    if (event.key !== "Enter" || !(event.target instanceof HTMLInputElement) || !event.target.closest("#bvsDialog")) return;
    event.preventDefault();
    (event.target.id.startsWith("bvsNew") ? $("bvsCreate") : $("bvsSave"))?.click();
  });

  document.addEventListener("DOMContentLoaded", () => {
    $("bvsDialog")?.addEventListener("cancel", event => { if (bvsPosting) event.preventDefault(); });
    $("bvsDialog")?.addEventListener("close", () => {
      const state = bvs;
      bvs = null;
      bvsLeave(state);
      if (bvsReturn?.isConnected) bvsReturn.focus();
      bvsReturn = null;
    });
  });
  root.addEventListener("pagehide", () => bvsLeave(bvs, true));

  root.bvsDraw = bvsDraw;
  root.bvsSaid = BVS_SAID;
})(typeof globalThis !== "undefined" ? globalThis : this);
