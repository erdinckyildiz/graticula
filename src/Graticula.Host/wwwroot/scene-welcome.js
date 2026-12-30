/*
  Scene Viewer's welcome — ADR-375, as ArcGIS's: over a new scene with nothing in it, the ways to begin one, the scenes the
  reader opened or saved last, scenes of the organisation, and where to read more. It is not a dialog: the panels beside
  it work, and beginning — a button here, a layer added, a tab chosen — takes it away. A classic script beside scene.js;
  every name in it starts with `scwe`.
*/
"use strict";

const SCWE_KEPT = "graticula-scene-recent";
const scweT = (key, ...values) => (window.GraticulaI18n ? window.GraticulaI18n.t(key, ...values) : String(key).replace(/\{(\d+)\}/g, (_, i) => String(values[Number(i)] ?? "")));

/** The scenes opened in this browser, newest first. */
function scweOpened() { try { const l = JSON.parse(localStorage.getItem(SCWE_KEPT)); return Array.isArray(l) ? l.filter(x => /^[0-9a-f]{32}$/i.test(x)) : []; } catch { return []; } }

/** Keeps a scene as opened here. */
function scweKeep(id) {
  if (!id) return;
  try { localStorage.setItem(SCWE_KEPT, JSON.stringify([id, ...scweOpened().filter(x => x !== id)].slice(0, 12))); } catch { /* private mode */ }
}

function scweCard(item) {
  const by = item.modified ? new Date(item.modified).toLocaleDateString(document.documentElement.lang || undefined, { dateStyle: "medium" }) : "";
  return `<li><a href="scene.html?id=${encodeURIComponent(item.id)}"><span class="wpic" data-wpic="${item.thumbnail ? scEscape(`/content/items/${item.id}/info/${item.thumbnail}`) : ""}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.4" aria-hidden="true"><path d="M12 3l8 4.500v9L12 21l-8-4.500v-9zM4 7.500l8 4.500 8-4.500M12 12v9"/></svg></span>
    <span class="wname" translate="no">${scEscape(item.title)}</span><span class="wsub">${by ? scEscape(scweT("Changed {0}", by)) : ""}</span></a></li>`;
}

/** Each card's picture, asked for with the reader's token, which an image's own address would not carry. */
async function scwePictures(box) {
  await Promise.all([...box.querySelectorAll("[data-wpic]")].filter(p => p.dataset.wpic).map(async p => {
    try {
      const answer = await fetch(SC_REST + p.dataset.wpic, { credentials: "same-origin", headers: scToken ? { Authorization: `Bearer ${scToken}` } : {} });
      if (!answer.ok || !/^image\//.test(answer.headers.get("Content-Type") || "")) return;
      const img = new Image(), url = URL.createObjectURL(await answer.blob());
      img.alt = "";
      img.addEventListener("load", () => URL.revokeObjectURL(url), { once: true });
      img.src = url;
      p.replaceChildren(img);
    } catch { /* the drawing stays */ }
  }));
}

async function scweOpen() {
  const box = sc$("welcome"), can = !!scState.user;
  // Another page's text about scenes is English and on GitHub, as the console's own links to the documentation are.
  const docs = "https://github.com/erdinckyildiz/graticula/blob/main/docs/";
  box.innerHTML = `<div class="whead"><h2 id="welcomeHead" tabindex="-1">Welcome to Scene Viewer</h2><button type="button" data-we="shut">Close</button></div>
    <p class="hint">A scene is your layers in three dimensions: buildings, terrain and what is above and below the ground.</p>
    <h3>${can ? "Begin a new scene" : "Look around"}</h3>
    <div class="row"><button type="button" class="primary" data-we="global">Global scene</button><button type="button" data-we="local">Local scene</button></div>
    <p class="hint">Global is the whole earth. Local is a flat area, which can be clipped and seen from below.</p>
    ${can ? `<h3 id="weRecentHead">Recent scenes</h3><div data-we-list="recent"><p class="hint">Reading…</p></div>` : ""}
    <h3 id="weSharedHead">${can ? "Scenes of your organization" : "Scenes shared with everyone"}</h3><div data-we-list="shared"><p class="hint">Reading…</p></div>
    <h3>Useful resources</h3>
    <ul class="wres">${can ? `<li><a href="/studio/content/new">Add your own data in Studio</a></li>` : ""}
      <li><a href="https://doc.arcgis.com/en/arcgis-online/get-started/get-started-with-scenes.htm" target="_blank" rel="noopener">What a scene can show, in ArcGIS’s documentation (opens in a new tab)</a></li>
      <li><a href="${docs}adr/ADR-270-scene-viewer-to-arcgis-enterprise-parity.md" target="_blank" rel="noopener">What this Scene Viewer does and does not do (opens in a new tab)</a></li></ul>`;
  box.hidden = false;
  // On a phone the welcome has the page to itself: no sheet over its lower half, no tools over its edge.
  document.body.classList.add("welcoming");
  if (SC_PHONE.matches) scOpenPanel(false);
  const read = async (q, more) => (await scPortal(`/search?q=${encodeURIComponent(q)}&num=12&${more}`)).results || [];
  const put = (name, list, none) => {
    const at = box.querySelector(`[data-we-list=${name}]`);
    if (!at) return;
    at.innerHTML = list === null ? `<p class="hint bad">The scenes could not be read.</p>` : list.length ? `<ul class="wcards">${list.map(scweCard).join("")}</ul>` : `<p class="hint">${none}</p>`;
    scwePictures(at);
  };
  const mine = !can ? Promise.resolve([]) : (async () => {
    const opened = scweOpened(), [own, seen] = await Promise.all([read(`type:"Web Scene" AND owner:"${scState.user}"`, "sortField=modified&sortOrder=desc"),
      opened.length ? read(`type:"Web Scene" AND (${opened.map(id => `id:${id}`).join(" OR ")})`, "") : []]);
    const all = new Map([...opened.map(id => seen.find(i => i.id === id)).filter(Boolean), ...own].map(i => [i.id, i]));
    return [...all.values()].slice(0, 6);
  })();
  const [recent, shared] = await Promise.all([mine.catch(() => null),
    read(`type:"Web Scene" AND ${can ? "(access:org OR access:public)" : "access:public"}`, "sortField=numviews&sortOrder=desc").catch(() => null)]);
  put("recent", recent, "The scenes you open and save are listed here.");
  put("shared", shared && shared.filter(i => !(recent || []).some(r => r.id === i.id)).slice(0, 6), can ? "No other scene is shared with you yet." : "No scene is shared with everyone yet.");
}

function scweShut(focus = false) {
  const box = sc$("welcome");
  if (box.hidden) return;
  const inside = box.contains(document.activeElement);
  box.hidden = true;
  document.body.classList.remove("welcoming");
  if (focus && SC_PHONE.matches && scCanEdit()) scShowTab("add");
  if (focus || inside) (document.querySelector("#tabs [aria-selected=true]") || sc$("viewDiv")).focus();
}

sc$("welcome").addEventListener("click", event => {
  const b = event.target.closest("[data-we]");
  if (!b) return;
  const now = scQuery.get("mode") === "local" ? "local" : "global";
  if (b.dataset.we !== "shut" && b.dataset.we !== now) { location.href = `scene.html${b.dataset.we === "local" ? "?mode=local" : ""}${b.dataset.we === "local" ? "&" : "?"}begun=1`; return; }
  scweShut(true);
});
// Beginning in another way is beginning too.
sc$("tabs").addEventListener("click", () => scweShut());
