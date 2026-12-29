/*
  A stream service's live feed — ADR-324 §5.10. Reads the service document, says where to POST and shows a sample
  request, and subscribes over the WebSocket the document names: each track drawn at its latest position.
  The page's own logic that needs no DOM is in stream-core.js (GraticulaStream), which tests/studio-js runs in Node.
*/
(function () {
  "use strict";

  const S = window.GraticulaStream;
  const $ = id => document.getElementById(id);
  const ID = (new URLSearchParams(location.search).get("id") || "").trim();
  const OSM = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
  const LIST_LENGTH = 12;
  /** Studio keeps the address across its sign-in and opens it after, so the item page is where a sign-in returns to. */
  const SIGN_IN = `/studio/#/item/${encodeURIComponent(ID)}`;
  const PRIVATE = "This stream is private. Sign in to see it.";

  let svToken = (() => { try { return sessionStorage.getItem("gis-token"); } catch { return null; } })();

  /** Trades the browsing cookie for a token of this tab's own, as the dashboard and the map viewer do (ADR-023 §4c). */
  async function svExchangeSession() {
    try {
      const r = await fetch("/rest/auth/session", { method: "POST", credentials: "same-origin" });
      if (!r.ok) return false;
      const body = await r.json();
      if (!body || typeof body.token !== "string" || !body.token) return false;
      svToken = body.token;
      try { sessionStorage.setItem("gis-token", svToken); } catch { /* private mode */ }
      return true;
    } catch { return false; }
  }

  async function svService() {
    const url = `/rest/services/hosted/${encodeURIComponent(ID)}/StreamServer?f=json`;
    const ask = () => fetch(url, { headers: svToken ? { Accept: "application/json", Authorization: "Bearer " + svToken } : { Accept: "application/json" } });
    let response = await ask();
    if ((response.status === 401 || response.status === 403 || response.status === 404 || response.status === 499) && await svExchangeSession()) {
      response = await ask();
    }
    const body = await response.json().catch(() => null);
    if (!response.ok || !body || body.error) {
      const error = new Error((body && body.error && body.error.message) || `The server answered ${response.status}.`);
      error.status = response.status;
      throw error;
    }
    return body;
  }

  /** The page's one refusal, across the whole page rather than in the panel's column. */
  function svProblem(text, signIn) {
    $("svMain").innerHTML = `<div id="svProblem" role="alert"></div>`;
    const box = $("svProblem");
    box.textContent = text;
    if (signIn) {
      const link = document.createElement("a");
      link.href = SIGN_IN;
      link.textContent = "Sign in";
      box.append(" ", link);
    }
  }

  // ------------------------------------------------------------------------------------------------------- copy

  async function svCopy(text, what) {
    try {
      await navigator.clipboard.writeText(text);
      $("svCopied").textContent = `Copied the ${what}.`;
    } catch {
      $("svCopied").textContent = `The ${what} could not be copied; select it and copy it yourself.`;
    }
  }

  // -------------------------------------------------------------------------------------------------------- map

  const svFeatures = new Map();   // track → ol.Feature
  const svLast = new Map();       // track → time it was last heard, in the order heard
  let svObservations = 0;
  let svFitted = false;
  let svSource = null;
  let svMap = null;
  let svSelected = null;          // the track chosen in the list or on the map

  function svStyles() {
    const css = getComputedStyle(document.documentElement);
    const accent = css.getPropertyValue("--accent").trim() || "#1565d8";
    const ink = css.getPropertyValue("--ink").trim() || "#101826";
    const plain = new ol.style.Style({
      image: new ol.style.Circle({ radius: 6, fill: new ol.style.Fill({ color: accent }), stroke: new ol.style.Stroke({ color: "#ffffff", width: 1.5 }) }),
      stroke: new ol.style.Stroke({ color: accent, width: 2 }),
      fill: new ol.style.Fill({ color: "rgba(21, 101, 216, .2)" }),
    });
    const chosen = new ol.style.Style({
      image: new ol.style.Circle({ radius: 9, fill: new ol.style.Fill({ color: accent }), stroke: new ol.style.Stroke({ color: ink, width: 3 }) }),
      stroke: new ol.style.Stroke({ color: ink, width: 4 }),
      fill: new ol.style.Fill({ color: "rgba(21, 101, 216, .35)" }),
      zIndex: 10,
    });
    const label = text => new ol.style.Style({
      text: new ol.style.Text({
        text, offsetY: -16, font: "600 12px system-ui, sans-serif",
        fill: new ol.style.Fill({ color: "#101826" }), stroke: new ol.style.Stroke({ color: "#ffffff", width: 3 }),
      }),
    });
    // A label from zoom 12 on, where the dots are far enough apart to carry one, and always on the chosen track.
    return (feature, resolution) => {
      const track = feature.get("track");
      const isChosen = track === svSelected;
      const styles = [isChosen ? chosen : plain];
      if (isChosen || resolution <= 40) styles.push(label(track));
      return styles;
    };
  }

  function svDrawMap() {
    svSource = new ol.source.Vector();
    svMap = new ol.Map({
      target: "svMap",
      layers: [
        new ol.layer.Tile({ source: new ol.source.XYZ({ url: OSM, attributions: "© OpenStreetMap contributors", maxZoom: 19 }) }),
        new ol.layer.Vector({ source: svSource, style: svStyles() }),
      ],
      view: new ol.View({ center: [0, 0], zoom: 2 }),
      controls: ol.control.defaults.defaults({ rotate: false }),
    });
    // A dot names its track: it is chosen, as a row of the list is.
    svMap.on("singleclick", event => {
      const hit = svMap.forEachFeatureAtPixel(event.pixel, f => f, { hitTolerance: 6 });
      if (hit) svChoose(hit.get("track"), false);
    });
    svMap.on("pointermove", event => {
      svMap.getTargetElement().style.cursor = svMap.hasFeatureAtPixel(event.pixel, { hitTolerance: 6 }) ? "pointer" : "";
    });
  }

  /** The chosen track's line: its last time, refreshed with the counts â€” not a live region either. */
  function svSaySelected() {
    if (svSelected === null) return;
    const feature = svFeatures.get(svSelected);
    const when = svLast.get(svSelected);
    $("svSelected").hidden = false;
    $("svSelected").textContent = feature && when ? `${svSelected}, last heard at ${when.toLocaleTimeString()}.` : `${svSelected} has no position yet.`;
  }

  function svChoose(track, zoom) {
    svSelected = track;
    svRover = track;
    const feature = svFeatures.get(track);
    svSaySelected();
    if (feature && zoom) {
      const extent = feature.getGeometry().getExtent();
      svMap.getView().fit(extent, { maxZoom: Math.max(14, svMap.getView().getZoom() || 0), duration: 250, padding: [64, 64, 64, 64] });
    }
    svSource.changed();
    // The chosen track moves to row 1 even while the list is held: it is the reader's own act.
    svDrawList();
  }

  const svEsri = new ol.format.EsriJSON();

  function svHeard(observation) {
    svObservations++;
    const track = observation.track ?? `#${svObservations}`;
    let geometry = null;
    if (observation.x !== null && observation.y !== null) geometry = new ol.geom.Point([observation.x, observation.y]);
    else if (observation.geometry) {
      try { geometry = svEsri.readGeometry(observation.geometry); } catch { geometry = null; }
    }
    if (geometry) {
      let feature = svFeatures.get(track);
      if (!feature) {
        feature = new ol.Feature({ geometry, track });
        svFeatures.set(track, feature);
        svSource.addFeature(feature);
      } else {
        feature.setGeometry(geometry);
      }
    }
    svLast.delete(track);
    svLast.set(track, new Date());
    svSoon();
  }

  // The list is updated in place, row by row, keyed by track. While focus or the pointer is inside it the order is held
  // (S.listRows), so the row under the pointer is the one clicked and the focused row is never pushed out. It is one tab
  // stop â€” the rover has tabindex 0, the rest -1 â€” and the arrow keys, Home and End move within it.
  const svRows = new Map();       // track â†’ its <li>
  let svPointerIn = false;
  let svRover = null;             // the row that takes the list's one tab stop

  const svList = () => $("svTracks");
  const svHeld = () => svPointerIn || svList().contains(document.activeElement);
  const svShown = () => [...svList().querySelectorAll("button[data-track]")].map(b => b.dataset.track);

  function svRow(track) {
    let item = svRows.get(track);
    if (!item) {
      item = document.createElement("li");
      const button = document.createElement("button");
      button.type = "button";
      button.dataset.track = track;
      button.append(document.createElement("span"), document.createElement("span"));
      button.firstElementChild.textContent = track;
      item.append(button);
      svRows.set(track, item);
    }
    return item;
  }

  function svDrawList() {
    const list = svList();
    const focused = list.contains(document.activeElement) && document.activeElement !== list ? document.activeElement : null;
    const held = svHeld();
    const { rows, more } = S.listRows(svLast, Date.now(), LIST_LENGTH, svSelected, held ? svShown() : null);
    const keep = new Set(rows.map(r => r.track));
    // Coming into the list lands on the chosen track, or on row 1; inside it, the row the arrow keys last reached.
    if (!held || svRover === null || !keep.has(svRover)) svRover = keep.has(svSelected) ? svSelected : (rows[0] ? rows[0].track : null);
    for (const [track, item] of svRows) {
      if (!keep.has(track)) { item.remove(); svRows.delete(track); }
    }
    rows.forEach(({ track, when, quiet }, i) => {
      const item = svRow(track);
      const button = item.firstElementChild;
      button.setAttribute("aria-pressed", String(track === svSelected));
      button.tabIndex = track === svRover ? 0 : -1;
      button.classList.toggle("quiet", quiet);
      const said = quiet ? `quiet since ${when.toLocaleTimeString()}` : when.toLocaleTimeString();
      if (button.lastElementChild.textContent !== said) button.lastElementChild.textContent = said;
      if (list.children[i] !== item) list.insertBefore(item, list.children[i] || null);
    });
    let tail = list.querySelector("li.more");
    if (more) {
      if (!tail) { tail = document.createElement("li"); tail.className = "more"; }
      tail.textContent = `+${S.count(more, "more track", "more tracks")}`;
      if (list.lastElementChild !== tail) list.append(tail);
    } else if (tail) tail.remove();
    // A row moved by the reader's own choice is focused again; a row that left takes focus to the list, never to the body.
    if (focused && !focused.isConnected) list.focus({ preventScroll: true });
    else if (focused && document.activeElement !== focused) focused.focus({ preventScroll: true });
  }

  function svListKeys(event) {
    const buttons = [...svList().querySelectorAll("button[data-track]")];
    if (!buttons.length) return;
    const at = buttons.indexOf(document.activeElement);
    let next = null;
    if (event.key === "ArrowDown") next = at < 0 ? 0 : Math.min(at + 1, buttons.length - 1);
    else if (event.key === "ArrowUp") next = at < 0 ? 0 : Math.max(at - 1, 0);
    else if (event.key === "Home") next = 0;
    else if (event.key === "End") next = buttons.length - 1;
    if (next === null) return;
    event.preventDefault();
    for (const b of buttons) b.tabIndex = -1;
    buttons[next].tabIndex = 0;
    svRover = buttons[next].dataset.track;
    buttons[next].focus();
  }

  // The counts and the list are redrawn at most twice a second; neither is a live region, so a busy stream does not talk
  // over the screen reader. The connection state is the live region, and it changes only when the connection does.
  let svPending = false;
  function svSoon() {
    if (svPending) return;
    svPending = true;
    setTimeout(() => {
      svPending = false;
      $("svCounts").textContent = `${S.count(svObservations, "observation", "observations")} from ${S.count(svLast.size, "track", "tracks")}.`;
      svDrawList();
      svSaySelected();
      if (!svFitted && svSource.getFeatures().length) {
        svFitted = true;
        svMap.getView().fit(svSource.getExtent(), { padding: [48, 48, 48, 48], maxZoom: 14, duration: 250 });
      }
    }, 500);
  }

  // ------------------------------------------------------------------------------------------------- the socket

  /** Closes that are an answer, not a dropped line: they are said and not retried. */
  const SAID = { private: PRIVATE, missing: "This stream is not there, or is not shared with you.",
    deleted: "This stream service was deleted.", refused: "The server refused the subscription." };
  let svDelay = 2;
  let svConnectedBefore = false;

  function svState(text, bad) {
    const state = $("svState");
    // Whether it is waiting is kept beside the words, which the reader may see in their own language (ADR-349).
    state.dataset.waiting = text.endsWith("Waiting for observations…") ? "yes" : "no";
    if (state.dataset.said !== text) { state.dataset.said = text; state.textContent = text; }
    state.classList.toggle("bad", !!bad);
  }

  /** The service's root, asked after a 1001 or a 1006: its status and body, or a null status when the request failed. */
  async function svAskRoot() {
    const stop = new AbortController();
    const timer = setTimeout(() => stop.abort(), 5000);
    try {
      const r = await fetch(`/rest/services/hosted/${encodeURIComponent(ID)}/StreamServer?f=json`, {
        signal: stop.signal, cache: "no-store",
        headers: svToken ? { Accept: "application/json", Authorization: "Bearer " + svToken } : { Accept: "application/json" } });
      return { status: r.status, body: await r.json().catch(() => null) };
    } catch {
      return { status: null, body: null };
    } finally {
      clearTimeout(timer);
    }
  }

  function svConnect(service) {
    // The token rides in the socket's query, so it goes only to a socket on this server (wss: for https:, ws: for http:).
    const bare = S.socketUrl(service, null, 3857);
    let own = false;
    try {
      const at = new URL(bare, location.href);
      own = at.host === location.host && at.protocol.replace(/^ws/, "http") === location.protocol;
    } catch { /* not an address */ }
    const url = own ? S.socketUrl(service, svToken, 3857) : bare;
    if (!url) {
      svState("The service names no WebSocket to subscribe to.", true);
      return;
    }
    const socket = new WebSocket(url);
    // The wait before trying again grows until a connection proves itself — a first message, or ten seconds open — so a
    // server that accepts and drops at once is not asked every two seconds, and the state does not flicker.
    // "Connected" is said only then too: a refusal or a drop a moment after the handshake would otherwise be announced as
    // a connection and taken back a tenth of a second later.
    let proven = null;
    const prove = heard => {
      clearTimeout(proven);
      proven = null;
      svDelay = 2;
      svState(svConnectedBefore ? "Connected again." : heard ? "Connected." : "Connected. Waiting for observations…");
      svConnectedBefore = true;
    };
    socket.addEventListener("open", () => { proven = setTimeout(() => prove(false), 10000); });
    socket.addEventListener("message", event => {
      if (proven) prove(true);
      else if (svObservations === 0 && $("svState").dataset.waiting === "yes") svState("Connected.");
      const message = S.readMessage(event.data, service.timeInfo && service.timeInfo.trackIdField);
      if (message && !message.filter) svHeard(message);
    });
    const end = (kind, code, reason) => {
      const said = SAID[kind];
      svState(code === 4400 && reason ? `${said} ${reason}` : said, true);
      $("svSignIn").hidden = kind !== "private";
      $("svSignIn").firstElementChild.href = SIGN_IN;
    };
    socket.addEventListener("close", async event => {
      clearTimeout(proven);
      if (S.isFinalClose(event.code)) {
        end(S.FINAL_CLOSES[event.code], event.code, event.reason);
        return;
      }
      // 1001 is Esri's close for a deleted stream and also what a restart or a proxy reload sends; the root says which.
      if (S.askAfterClose(event.code)) {
        const { status, body } = await svAskRoot();
        const kind = S.afterGoingAway(status, body);
        if (kind !== "retry") { end(kind, event.code, ""); return; }
      }
      svState(`Disconnected. Trying again in ${svDelay} seconds…`, true);
      setTimeout(() => svConnect(service), svDelay * 1000);
      svDelay = S.nextDelay(svDelay);
    });
  }

  // ------------------------------------------------------------------------------------------------------ start

  async function svStart() {
    if (!ID) {
      svProblem("No stream service is named. Open one from its item page in Content.");
      return;
    }
    $("svBack").href = SIGN_IN;
    $("svBack").textContent = "← Item";
    let service;
    try {
      service = await svService();
    } catch (e) {
      const refused = e.status === 401 || e.status === 403 || e.status === 499;
      svProblem(refused ? PRIVATE : `The stream service could not be opened: ${String(e.message).replace(/\.+$/, "")}.`, refused);
      return;
    }
    // The document can be read on the browsing cookie, and a WebSocket carries no header: it needs this tab's own token.
    if (!svToken) await svExchangeSession();
    $("svTitle").textContent = service.name || "Stream service";
    document.title = `${service.name || "Stream service"} · Graticula`;
    const ingest = `${location.origin}/rest/services/hosted/${encodeURIComponent(ID)}/StreamServer/broadcast`;
    $("svIngest").value = ingest;
    $("svCurl").textContent = S.curl(ingest, service);
    $("svCopyIngest").addEventListener("click", () => svCopy(ingest, "address"));
    $("svCopyCurl").addEventListener("click", () => svCopy($("svCurl").textContent, "sample request"));
    $("svTracks").addEventListener("click", event => {
      const row = event.target instanceof Element ? event.target.closest("button[data-track]") : null;
      if (row) svChoose(row.dataset.track, true);
    });
    $("svTracks").addEventListener("keydown", svListKeys);
    $("svTracks").addEventListener("pointerenter", () => { svPointerIn = true; });
    $("svTracks").addEventListener("pointerleave", () => { svPointerIn = false; svSoon(); });
    $("svTracks").addEventListener("focusout", event => {
      if (!$("svTracks").contains(event.relatedTarget)) svSoon();
    });
    svDrawMap();
    svConnect(service);
    // What the stream does with what it receives, for who may see it (ADR-381, stream-rules.js).
    document.addEventListener("graticula-stream-changed", async () => {
      try { $("svCurl").textContent = S.curl(ingest, await svService()); } catch { /* the sample stays as it was */ }
    });
    document.dispatchEvent(new CustomEvent("graticula-stream-ready"));
    // A track goes quiet without a message saying so; the list looks again every five seconds.
    setInterval(() => { if (svLast.size) svDrawList(); }, 5000);
  }

  svStart();
})();
