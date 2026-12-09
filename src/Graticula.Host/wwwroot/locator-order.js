/*
  Organization › Settings › Geocoding — D-529, ADR-326 §5.7: the order in which the portal names this organization's
  locators to ArcGIS clients (`helperServices.geocode`), read and written through `GET`/`PUT /admin/settings/locators`.
  ArcGIS Enterprise keeps the same list under Organization › Settings › Utility services › Geocoding.

  Its own file, and every name in it starts with `lo`: Studio's classic scripts share one namespace. Reordering is by
  Move up and Move down buttons, so it works from the keyboard and on a phone; nothing is dragged. A move redraws the
  list and puts the cursor back on the same button of the entry that moved; a button that cannot act (Move up on the
  first entry) is `aria-disabled`, not `disabled`, so it keeps the focus it has. The page's sentences arrive in regions
  with aria-live that are on the page before them.
*/
(function (root) {
  "use strict";

  /** The list with the entry at `index` moved by `delta` places; the same list when it cannot move. */
  function loMove(list, index, delta) {
    const to = index + delta;
    if (index < 0 || index >= list.length || to < 0 || to >= list.length) return list.slice();
    const moved = list.slice();
    const [entry] = moved.splice(index, 1);
    moved.splice(to, 0, entry);
    return moved;
  }

  /** Whether two orders name the same entries in the same order. */
  const loSame = (a, b) => a.length === b.length && a.every((e, i) => e.id === b[i].id);

  /** What an entry is called on screen, with what clients get from it. */
  function loLabel(entry) {
    const what = entry.id === "photon" ? "OpenStreetMap search" : "Your locator";
    return entry.available === false ? `${entry.title} — not configured on this server, so clients are not offered it` : `${entry.title} — ${what}`;
  }

  /** The sentence said after a move. */
  function loMovedSentence(entry, at, count) {
    return `${entry.title} moved to ${at + 1} of ${count}.`;
  }

  /** What the page says about the order as a whole. */
  function loOrderSentence(order) {
    const offered = order.filter(e => e.available !== false);
    if (!offered.length) return "Clients are offered no locator: Map Viewer's search and the Search widget find no addresses.";
    return `Clients try ${offered[0].title} first${offered.length > 1 ? `, then ${offered.slice(1).map(e => e.title).join(", then ")}` : ""}. `
      + "Each is offered only to people who may use it.";
  }

  const pure = { loMove, loSame, loLabel, loMovedSentence, loOrderSentence };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }
  root.GraticulaLocatorOrder = pure;

  const $ = id => document.getElementById(id);
  const loEscape = value => String(value ?? "").replace(/[&<>"']/g,
    c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

  /** What the server last said is saved, and what is on screen. */
  let loSaved = [];
  let loOrder = [];
  let loOthers = [];
  let loBusy = false;

  function loHeaders(json) {
    const headers = { Accept: "application/json" };
    try { const t = sessionStorage.getItem("gis-token"); if (t) headers.Authorization = "Bearer " + t; } catch { /* no storage */ }
    if (json) headers["Content-Type"] = "application/json";
    return headers;
  }

  async function loJson(url, init) {
    const response = await fetch(url, init || { headers: loHeaders() });
    const answer = await response.json().catch(() => null);
    if (!response.ok || !answer || answer.error) {
      const said = (answer && ((answer.error && (answer.error.message || answer.error)) || answer.message || answer.title)) || `${response.status}`;
      const error = new Error(String(said).replace(/\.+$/, ""));
      error.status = response.status;
      throw error;
    }
    return answer;
  }

  function loStyle() {
    if ($("loStyle")) return;
    const style = document.createElement("style");
    style.id = "loStyle";
    style.textContent = `
      .lo-list { list-style: none; margin: 8px 0 12px; padding: 0; counter-reset: lo; }
      .lo-list li { display: flex; flex-wrap: wrap; gap: 6px 12px; align-items: center; justify-content: space-between;
        padding: 8px 0; border-bottom: 1px solid var(--rule); }
      .lo-list li > .lo-name { flex: 1 1 14rem; min-width: 0; overflow-wrap: anywhere; }
      .lo-order li > .lo-name::before { counter-increment: lo; content: counter(lo) ". "; font-weight: 600;
        font-variant-numeric: tabular-nums; }
      .lo-list .lo-acts { display: flex; flex-wrap: wrap; gap: 6px; }
      .lo-list .lo-acts button { min-height: 36px; }
      .lo-list .lo-off { color: var(--muted); }
      #loCard button[aria-disabled="true"] { opacity: .55; cursor: default; }
      #loCard h5 { margin: 12px 0 0; }`;
    document.head.appendChild(style);
  }

  function loOrderMarkup() {
    if (!loOrder.length) return `<li><span class="lo-name">None. Clients are offered no locator.</span></li>`;
    return loOrder.map((e, i) => {
      const first = i === 0;
      const last = i === loOrder.length - 1;
      return `<li data-lo-entry="${loEscape(e.id)}">
        <span class="lo-name${e.available === false ? " lo-off" : ""}">${loEscape(loLabel(e))}</span>
        <span class="lo-acts">
          <button type="button" class="tiny" data-lo-act="up" data-lo-id="${loEscape(e.id)}"${first ? ` aria-disabled="true"` : ""}>Move up<span class="sr-only"> ${loEscape(e.title)}</span></button>
          <button type="button" class="tiny" data-lo-act="down" data-lo-id="${loEscape(e.id)}"${last ? ` aria-disabled="true"` : ""}>Move down<span class="sr-only"> ${loEscape(e.title)}</span></button>
          <button type="button" class="tiny" data-lo-act="remove" data-lo-id="${loEscape(e.id)}">Remove<span class="sr-only"> ${loEscape(e.title)}</span></button>
        </span></li>`;
    }).join("");
  }

  function loOthersMarkup() {
    if (!loOthers.length) return `<li><span class="lo-name">Every locator is in the list.</span></li>`;
    return loOthers.map(e => `<li data-lo-other="${loEscape(e.id)}">
        <span class="lo-name">${loEscape(loLabel(e))}</span>
        <span class="lo-acts"><button type="button" class="tiny" data-lo-act="add" data-lo-id="${loEscape(e.id)}">Add<span class="sr-only"> ${loEscape(e.title)}</span></button></span>
      </li>`).join("");
  }

  /** Redraws the two lists and the dirty line; the card around them, its Save and its status lines stay. */
  function loRedraw(focus) {
    $("loOrderList").innerHTML = loOrderMarkup();
    $("loOthersList").innerHTML = loOthersMarkup();
    const dirty = !loSame(loOrder, loSaved);
    $("loDirty").textContent = dirty ? "Unsaved changes." : "No unsaved changes.";
    $("loSave").setAttribute("aria-disabled", dirty ? "false" : "true");
    $("loDiscard").hidden = !dirty;
    if (focus) {
      const button = document.querySelector(`#loCard [data-lo-act="${focus.act}"][data-lo-id="${CSS.escape(focus.id)}"]`);
      (button || $("loOrderHead")).focus();
    }
  }

  /** Draws the card from GET /admin/settings/locators; called by console.js when the page is shown. */
  async function loLoad() {
    const card = $("loCard");
    if (!card) return;
    loStyle();
    let answer;
    try {
      answer = await loJson("/admin/settings/locators");
    } catch (e) {
      card.innerHTML = `<h4>Locators</h4><p class="hint" role="status" aria-live="polite">${e.status === 403
        ? "The order is set by an administrator who manages this organization's server settings."
        : `The locators could not be read: ${loEscape(e.message)}.`}</p>`;
      return;
    }
    loSaved = (answer.order || []).slice();
    loOrder = loSaved.slice();
    loOthers = (answer.others || []).slice();
    card.innerHTML = `
      <h4 id="loOrderHead" tabindex="-1">Locators</h4>
      <p class="hint">The locators Map Viewer's search, the Maps SDK's Search widget, ArcGIS Pro and the ArcGIS API for
        Python are offered by this portal, first first — what they read as its geocode utility services. A client tries
        the first it may use; each locator is offered only to people who may use it, by its own sharing. ArcGIS Enterprise
        has this under Organization › Settings › Utility services › Geocoding.</p>
      <ol class="lo-list lo-order" id="loOrderList" aria-labelledby="loOrderHead"></ol>
      <h5 id="loOthersHead">Not offered</h5>
      <p class="hint">Locators made here, and the OpenStreetMap search when this server has one, that clients are not
        offered. New item › Locator makes one; a new locator joins the end of the list.</p>
      <ul class="lo-list" id="loOthersList" aria-labelledby="loOthersHead"></ul>
      <p class="hint" id="loMoved" role="status" aria-live="polite"></p>
      <div class="row">
        <span class="val" id="loDirty" role="status" aria-live="polite"></span>
        <button type="button" class="ghost" id="loDiscard" hidden>Discard</button>
        <button type="button" class="primary" id="loSave" aria-describedby="loSays">Save locator order</button>
      </div>
      <p class="hint" id="loSays" role="status" aria-live="polite">${loEscape(loOrderSentence(loSaved))}</p>`;
    loRedraw(null);
  }

  function loAct(button) {
    if (button.getAttribute("aria-disabled") === "true" || loBusy) return;
    const act = button.dataset.loAct;
    const id = button.dataset.loId;
    const at = loOrder.findIndex(e => e.id === id);
    if (act === "up" || act === "down") {
      const to = at + (act === "up" ? -1 : 1);
      loOrder = loMove(loOrder, at, act === "up" ? -1 : 1);
      // The cursor stays on the button that was pressed, on the entry that moved — at an end it is aria-disabled and a
      // second press does nothing, rather than the cursor jumping to the other button and the next press undoing it.
      loRedraw({ act, id });
      $("loMoved").textContent = loMovedSentence(loOrder[to], to, loOrder.length);
    } else if (act === "remove") {
      const [gone] = loOrder.splice(at, 1);
      loOthers.push(gone);
      const next = loOrder[at] || loOrder[at - 1];
      loRedraw(next ? { act: "remove", id: next.id } : { act: "add", id: gone.id });
      $("loMoved").textContent = `${gone.title} removed: clients will not be offered it once saved.`;
    } else if (act === "add") {
      const index = loOthers.findIndex(e => e.id === id);
      const [added] = loOthers.splice(index, 1);
      loOrder.push(added);
      loRedraw({ act: loOrder.length > 1 ? "up" : "remove", id: added.id });
      $("loMoved").textContent = `${added.title} added at ${loOrder.length} of ${loOrder.length}.`;
    }
  }

  async function loSave(button) {
    if (loBusy || button.getAttribute("aria-disabled") === "true") return;
    loBusy = true;
    button.setAttribute("aria-disabled", "true");
    $("loSays").textContent = "Saving…";
    try {
      await loJson("/admin/settings/locators", {
        method: "PUT", headers: loHeaders(true), body: JSON.stringify({ order: loOrder.map(e => e.id) }),
      });
      loSaved = loOrder.slice();
      $("loSays").textContent = `Saved. ${loOrderSentence(loSaved)}`;
    } catch (e) {
      $("loSays").textContent = `Not saved: ${e.message}.`;
    } finally {
      loBusy = false;
      loRedraw(null);
      if (document.activeElement === document.body) button.focus();
    }
  }

  function loDiscard() {
    const all = loOrder.concat(loOthers);
    loOthers = all.filter(e => !loSaved.some(s => s.id === e.id));
    loOrder = loSaved.slice();
    loRedraw(null);
    $("loMoved").textContent = "Changes discarded.";
    $("loSave").focus();
  }

  root.loLoad = loLoad;

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#loCard [data-lo-act], #loSave, #loDiscard") : null;
    if (!t) return;
    if (t.id === "loSave") loSave(t);
    else if (t.id === "loDiscard") loDiscard();
    else loAct(t);
  });
})(typeof globalThis !== "undefined" ? globalThis : this);
