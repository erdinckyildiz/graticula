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

  function svProblem(text, signIn) {
    $("svMain").innerHTML = `<div id="svProblem" role="alert"></div>`;
    const box = $("svProblem");
    box.textContent = text;
    if (signIn) {
      const link = document.createElement("a");
      link.href = "/studio/";
      link.textContent = " Sign in";
      box.append(link);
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
  const svLast = new Map();       // track → time it was last heard
  let svObservations = 0;
  let svFitted = false;
  let svSource = null;
  let svMap = null;

  function svDrawMap() {
    svSource = new ol.source.Vector();
    const accent = getComputedStyle(document.documentElement).getPropertyValue("--accent").trim() || "#1565d8";
    const style = new ol.style.Style({
      image: new ol.style.Circle({ radius: 6, fill: new ol.style.Fill({ color: accent }), stroke: new ol.style.Stroke({ color: "#ffffff", width: 1.5 }) }),
      stroke: new ol.style.Stroke({ color: accent, width: 2 }),
      fill: new ol.style.Fill({ color: "rgba(21, 101, 216, .2)" }),
    });
    svMap = new ol.Map({
      target: "svMap",
      layers: [
        new ol.layer.Tile({ source: new ol.source.XYZ({ url: OSM, attributions: "© OpenStreetMap contributors", maxZoom: 19 }) }),
        new ol.layer.Vector({ source: svSource, style }),
      ],
      view: new ol.View({ center: [0, 0], zoom: 2 }),
      controls: ol.control.defaults.defaults({ rotate: false }),
    });
  }

  const svEsri = new ol.format.EsriJSON();

  function svHeard(observation) {
    svObservations++;
    if (svObservations === 1) svState("Connected.");
    const track = observation.track ?? `#${svObservations}`;
    let geometry = null;
    if (observation.x !== null && observation.y !== null) geometry = new ol.geom.Point([observation.x, observation.y]);
    else if (observation.geometry) {
      try { geometry = svEsri.readGeometry(observation.geometry); } catch { geometry = null; }
    }
    if (geometry) {
      let feature = svFeatures.get(track);
      if (!feature) {
        feature = new ol.Feature({ geometry });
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

  // The counts and the list are redrawn at most twice a second; neither is a live region, so a busy stream does not talk
  // over the screen reader. The connection state is the live region, and it changes only when the connection does.
  let svPending = false;
  function svSoon() {
    if (svPending) return;
    svPending = true;
    setTimeout(() => {
      svPending = false;
      $("svCounts").textContent = `${S.count(svObservations, "observation", "observations")} from ${S.count(svLast.size, "track", "tracks")}.`;
      const latest = [...svLast.entries()].reverse().slice(0, LIST_LENGTH);
      $("svTracks").replaceChildren(...latest.map(([track, when]) => {
        const item = document.createElement("li");
        const name = document.createElement("span");
        name.textContent = track;
        const time = document.createElement("span");
        time.textContent = when.toLocaleTimeString();
        item.append(name, time);
        return item;
      }));
      if (!svFitted && svSource.getFeatures().length) {
        svFitted = true;
        svMap.getView().fit(svSource.getExtent(), { padding: [48, 48, 48, 48], maxZoom: 14, duration: 250 });
      }
    }, 500);
  }

  // ------------------------------------------------------------------------------------------------- the socket

  const FINAL = { 4401: "This stream needs a sign-in.", 4404: "This stream is not there, or is not shared with you.", 1008: "The server closed the feed." };
  let svDelay = 2;

  function svState(text, bad) {
    const state = $("svState");
    if (state.textContent !== text) state.textContent = text;
    state.classList.toggle("bad", !!bad);
  }

  function svConnect(service) {
    const url = S.socketUrl(service, svToken, 3857);
    if (!url) {
      svState("The service names no WebSocket to subscribe to.", true);
      return;
    }
    const socket = new WebSocket(url);
    socket.addEventListener("open", () => {
      svDelay = 2;
      svState(svObservations ? "Connected again." : "Connected. Waiting for observations…");
    });
    socket.addEventListener("message", event => {
      const message = S.readMessage(event.data, service.timeInfo && service.timeInfo.trackIdField);
      if (message && !message.filter) svHeard(message);
    });
    socket.addEventListener("close", event => {
      if (FINAL[event.code]) {
        svState(FINAL[event.code] + (event.reason ? ` ${event.reason}` : ""), true);
        return;
      }
      svState(`Disconnected. Trying again in ${svDelay} seconds…`, true);
      setTimeout(() => svConnect(service), svDelay * 1000);
      svDelay = Math.min(svDelay * 2, 30);
    });
  }

  // ------------------------------------------------------------------------------------------------------ start

  async function svStart() {
    if (!ID) {
      svProblem("No stream service is named. Open one from its item page in Content.");
      return;
    }
    $("svBack").href = `/studio/#/item/${encodeURIComponent(ID)}`;
    $("svBack").textContent = "← Item";
    let service;
    try {
      service = await svService();
    } catch (e) {
      svProblem(`The stream service could not be opened: ${String(e.message).replace(/\.+$/, "")}.`, e.status === 401 || e.status === 403 || e.status === 499);
      return;
    }
    $("svTitle").textContent = service.name || "Stream service";
    document.title = `${service.name || "Stream service"} · Graticula`;
    const ingest = `${location.origin}/rest/services/hosted/${encodeURIComponent(ID)}/StreamServer/broadcast`;
    $("svIngest").value = ingest;
    $("svCurl").textContent = S.curl(ingest, service);
    $("svCopyIngest").addEventListener("click", () => svCopy(ingest, "address"));
    $("svCopyCurl").addEventListener("click", () => svCopy($("svCurl").textContent, "sample request"));
    svDrawMap();
    svConnect(service);
  }

  svStart();
})();
