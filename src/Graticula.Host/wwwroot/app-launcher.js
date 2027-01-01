/*
  Studio's apps behind one button at the top right, as ArcGIS Enterprise's app launcher keeps them — owner, 2026-12-13:
  *"Aslında forms a studio içinden nasıl gidilir bilmiyorum. Arcgis sağ tarafta ilave uygulamalar için bir düğme
  kullanıyor."* A form, a dashboard and a map's Field Maps settings were each a step inside Content's New item or an
  item's Settings, and nothing on the bar said they existed.

  The list is the owner's choice from Enterprise 2025.2's own launcher, read 2026-12-13: the apps Graticula has an
  answer to — Map Viewer, Dashboards, Forms (for Survey123), Field Maps and Experience Builder. Scene Viewer was left
  out by the owner; Scene is on the bar already. Forms and Dashboards are galleries of their own (app-galleries.js,
  ADR-353). Field Maps has no page here: its link is /studio/content?app=fieldmaps, and Content, once drawn, presses the
  control a person would, the Web map filter. Nothing here is a second copy of a screen.

  Its own file, every name in it starts with `apl`: Studio's classic scripts share one namespace. It runs on Content
  (index.html) and on the Map, Scene and Dashboard pages, and carries its own few style rules because their sheets differ.
*/
"use strict";

(function aplInstall() {
  /** Read before console.js routes, which may write the address again. */
  const aplAsked = new URLSearchParams(location.search).get("app");

  const APL_APPS = [
    { key: "mapviewer", name: "Map Viewer", href: "/studio/webmap.html", says: "Make and edit web maps",
      icon: '<path d="M3 6l6-2 6 2 6-2v14l-6 2-6-2-6 2z"/><path d="M9 4v14M15 6v14"/>' },
    { key: "dashboard", name: "Dashboards", href: "/studio/dashboards", says: "Your dashboards, and a new one",
      icon: '<rect x="3" y="3" width="18" height="18" rx="2"/><path d="M7 16v-3M12 16V8M17 16v-5"/>' },
    { key: "form", name: "Forms", href: "/studio/forms", says: "Your forms, and a new one",
      icon: '<rect x="5" y="3" width="14" height="18" rx="2"/><path d="M9 8h6M9 12h6M9 16h3"/>' },
    { key: "fieldmaps", name: "Field Maps", href: "/studio/content?app=fieldmaps",
      says: "Choose a map for ArcGIS Field Maps: its tasks and offline areas are in its Settings",
      icon: '<rect x="7" y="2" width="10" height="20" rx="2"/><path d="M12 7a2.5 2.5 0 0 1 2.5 2.5c0 2-2.5 4.5-2.5 4.5s-2.5-2.5-2.5-4.5A2.5 2.5 0 0 1 12 7z"/>' },
    // Studio's own builder since ADR-361 §5.9; Esri's Developer Edition against this portal stays in deployment.md §9.
    { key: "exb", name: "Experience Builder", href: "/studio/experiences", says: "Your experiences, and a new one",
      icon: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M3 9h18M9 9v11"/>' },
    // ADR-384 §5.7: StoryMaps' and Instant Apps' homes.
    { key: "story", name: "Stories", href: "/studio/stories", says: "Your stories, briefings and collections, and a new one",
      icon: '<path d="M4 5a2 2 0 0 1 2-2h13v15H6a2 2 0 0 0-2 2z"/><path d="M4 20a2 2 0 0 0 2 2h13v-4M8 8h7M8 12h5"/>' },
    { key: "instant", name: "Instant apps", href: "/studio/instantapps", says: "Your instant apps, and a new one",
      icon: '<path d="M13 2L5 13h6l-1 9 8-12h-6z"/>' },
    // ADR-386 §5.8: ArcGIS Enterprise Sites' home.
    { key: "site", name: "Sites", href: "/studio/sites", says: "Your web sites, and a new one",
      icon: '<circle cx="12" cy="12" r="9"/><ellipse cx="12" cy="12" rx="4" ry="9"/><path d="M3 12h18"/>' },
    { key: "notebook", name: "Notebooks", href: "/studio/notebooks", says: "Your Python notebooks, and a new one",
      icon: '<rect x="5" y="3" width="15" height="18" rx="2"/><path d="M9 3v18M3 7h4M3 12h4M3 17h4M12 8h5M12 12h5"/>' },
    { key: "workflow", name: "Workflows", href: "/studio/workflows", says: "Your workflows, the jobs in them and a new one",
      icon: '<rect x="8" y="2.5" width="8" height="5" rx="1"/><rect x="2.5" y="16.5" width="8" height="5" rx="1"/><rect x="13.5" y="16.5" width="8" height="5" rx="1"/><path d="M12 7.5V12M6.5 16.5V12h11v4.5"/>' },
    { key: "knowledge", name: "Knowledge graphs", href: "/studio/knowledge", says: "Your knowledge graphs, and a new one",
      icon: '<circle cx="6" cy="6" r="3"/><circle cx="18" cy="8" r="3"/><circle cx="9" cy="18" r="3"/><path d="M8.9 6.5l6.2 1M7 8.8l1.3 6.3M15.9 10.2l-4.8 5.6"/>' },
    // ADR-398: hidden until the server says there is something here for who is asking.
    { key: "field", name: "Graticula Field", href: "/studio/field.html", says: "Where people in the field are",
      icon: '<path d="M12 21s-6.5-6-6.5-11a6.5 6.5 0 0 1 13 0c0 5-6.5 11-6.5 11z"/><circle cx="12" cy="10" r="2.4"/>' },
  ];

  const style = document.createElement("style");
  style.textContent = `
    #aplWrap { position: relative; display: inline-flex; align-items: center; flex: none; }
    #aplOpen { display: inline-flex; align-items: center; justify-content: center; width: 36px; height: 36px; padding: 0;
      background: none; border: 1px solid transparent; border-radius: var(--round, 4px); color: var(--ink, #1b2430); cursor: pointer; }
    #aplOpen:hover, #aplOpen[aria-expanded="true"] { background: var(--surface-2, rgba(0,0,0,.05)); }
    #aplOpen:focus-visible { outline: 2px solid var(--accent, #1565d8); outline-offset: 2px; }
    #aplSheet { position: fixed; z-index: 200; width: 312px; max-width: calc(100vw - 16px); max-height: calc(100vh - 80px);
      overflow: auto; background: var(--surface, #fff); color: var(--ink, #1b2430);
      border: 1px solid var(--rule-strong, #cfd7e3); border-radius: var(--round, 4px);
      box-shadow: var(--float, 0 8px 24px rgba(0,0,0,.18)); padding: 8px; }
    #aplSheet[hidden] { display: none; }
    @media (max-width: 720px) { #aplOpen { width: 44px; height: 44px; } #aplWrap { padding: 0 !important; border: 0 !important; } }
    #aplSheet h2 { font-size: 12.5px; font-weight: 600; color: var(--muted, #566275); margin: 4px 8px 8px; }
    #aplSheet ul { list-style: none; margin: 0; padding: 0; display: grid; grid-template-columns: repeat(3, 1fr); gap: 4px; }
    #aplSheet a { display: flex; flex-direction: column; align-items: center; gap: 6px; padding: 12px 4px 10px;
      min-height: 88px; border-radius: var(--round, 4px); color: var(--ink, #1b2430); text-decoration: none;
      text-align: center; font-size: 13px; line-height: 1.25; }
    #aplSheet a:hover { background: var(--surface-2, rgba(0,0,0,.05)); }
    #aplSheet a:focus-visible { outline: 2px solid var(--accent, #1565d8); outline-offset: -2px; }
    #aplSheet a[aria-current="page"] { font-weight: 650; }
    #aplSheet .aplglyph { display: inline-flex; align-items: center; justify-content: center; width: 40px; height: 40px;
      border-radius: 8px; background: var(--surface-2, #f1f4f8); color: var(--accent-ink, #1257c2); }
    #aplSheet .aplout { font-size: 11.5px; color: var(--muted, #566275); }
  `;
  document.head.appendChild(style);

  const grid = '<svg viewBox="0 0 24 24" width="20" height="20" fill="currentColor" aria-hidden="true" focusable="false">'
    + [5, 12, 19].map(y => [5, 12, 19].map(x => `<circle cx="${x}" cy="${y}" r="1.9"/>`).join("")).join("") + "</svg>";

  const wrap = document.createElement("div");
  wrap.id = "aplWrap";
  wrap.innerHTML = `<button type="button" id="aplOpen" aria-label="Apps" title="Apps" aria-haspopup="true"
      aria-expanded="false" aria-controls="aplSheet">${grid}</button>`;
  const sheet = document.createElement("nav");
  sheet.id = "aplSheet";
  sheet.hidden = true;
  sheet.setAttribute("aria-labelledby", "aplHead");
  const here = location.pathname.replace(/\/+$/, "");
  sheet.innerHTML = `<h2 id="aplHead">Apps</h2><ul>${APL_APPS.map(a => `<li><a href="${a.href}" data-apl="${a.key}" title="${a.says}"${!a.external && a.href === here ? ' aria-current="page"' : ""}>
      <span class="aplglyph"><svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8"
        stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">${a.icon}</svg></span>
      <span>${a.name}</span>${a.external ? '<span class="aplout">New tab</span>' : ""}</a></li>`).join("")}</ul>`;
  for (const out of sheet.querySelectorAll("a")) {
    if (!APL_APPS.find(a => a.key === out.dataset.apl).external) continue;
    out.target = "_blank";
    out.rel = "noopener";
  }
  const button = wrap.querySelector("#aplOpen");

  /**
   * Forms is closed to a viewer — owner decision 2026-12-19, ADR-362 §5.24: *"o sayfa ona kapalı olmalı"*. An account
   * that neither edits features nor creates content (console.js formsOpenToMe) fills in only forms shared with everyone, from their links, and has no Forms app. The
   * server refuses the rest; this only keeps the launcher from offering a page that would say so. Asked of `whoami`
   * here because the launcher runs on pages whose scripts do not keep the privileges.
   */
  // Asked again each time the sheet opens, not only at load: a sign-in in place (Content's own dialog) changes who is
  // asking without reloading the page, and a launcher gated once kept offering Forms to the viewer who signed in after
  // it (ux review 53). The item is hidden rather than removed, so signing in as an editor brings it back.
  async function aplGateForms() {
    const item = sheet.querySelector('[data-apl="form"]')?.closest("li");
    if (!item) return;
    try {
      const stored = sessionStorage.getItem("gis-token");
      const answer = await fetch("/rest/whoami", { headers: stored ? { Authorization: "Bearer " + stored } : {} });
      const me = answer.ok ? await answer.json() : null;
      const held = new Set(me?.privileges || []);
      item.hidden = !!me?.authenticated
        && !(held.has("features:edit") || held.has("content:create") || held.has("admin:manageAllContent"));
    } catch { /* the launcher keeps every app; the page itself says what it refuses */ }
  }
  aplGateForms();

  /** Graticula Field is for whoever a view names and for administrators; asked when the sheet opens, and the last of the list. */
  const aplField = sheet.querySelector('[data-apl="field"]').closest("li");
  aplField.hidden = true;
  async function aplGateField() {
    try {
      const stored = sessionStorage.getItem("gis-token");
      const answer = await fetch("/field/me", { headers: stored ? { Authorization: "Bearer " + stored } : {} });
      const me = answer.ok ? await answer.json() : null;
      aplField.hidden = !(me && (me.administers || (me.enabled && (me.mayShare || me.views.length))));
    } catch { aplField.hidden = true; }
  }

  /**
   * Where the button goes: beside the account on Content, first in the bar's end on the other pages. On Content's phone
   * bar (720 pixels and below) the account line is inside the drawer and hidden there, so the button is in the bar
   * itself, before the search, where ArcGIS's phone header keeps it.
   */
  const aplPhone = window.matchMedia("(max-width: 720px)");
  function aplPlace() {
    const account = document.getElementById("userMenu");
    const search = document.getElementById("barSearch");
    if (account && account.parentElement) {
      if (aplPhone.matches && search) search.parentElement.insertBefore(wrap, search);
      else account.parentElement.insertBefore(wrap, account);
      return true;
    }
    const end = document.querySelector("#studioBar .end");
    if (end) { end.insertBefore(wrap, end.firstChild); return true; }
    return false;
  }
  // The sheet is the button's next sibling, so Tab and Shift+Tab go from one to the other (WCAG 2.4.3); it is fixed,
  // so where it sits in the page does not move it.
  wrap.appendChild(sheet);
  if (!aplPlace()) return;
  aplPhone.addEventListener("change", () => { aplClose(false); aplPlace(); });

  /** On Content the bar is shared with Server and System, and the apps are Studio's. */
  function aplShowFor() {
    // Until Content's router has said which surface this is, the address says it.
    const surface = document.documentElement.dataset.surface
      || (/^\/(server|system)(\/|$)/.test(location.pathname) ? "server" : "studio");
    wrap.hidden = surface !== "studio";
    if (wrap.hidden) aplClose(false);
  }
  new MutationObserver(aplShowFor).observe(document.documentElement, { attributes: true, attributeFilter: ["data-surface"] });

  function aplPosition() {
    const r = button.getBoundingClientRect();
    const width = Math.min(312, window.innerWidth - 16);
    // Under the button's outer edge: its right in a left-to-right page, its left in Arabic.
    const rtl = getComputedStyle(button).direction === "rtl";
    const left = Math.max(8, Math.min(rtl ? r.left : r.right - width, window.innerWidth - width - 8));
    sheet.style.left = `${left}px`;
    sheet.style.top = `${Math.round(r.bottom + 6)}px`;
  }

  function aplOpen() {
    aplGateForms();
    aplGateField();
    aplPosition();
    sheet.hidden = false;
    button.setAttribute("aria-expanded", "true");
    const first = sheet.querySelector("a");
    if (first) first.focus();
  }

  function aplClose(refocus) {
    if (sheet.hidden) return;
    sheet.hidden = true;
    button.setAttribute("aria-expanded", "false");
    if (refocus) button.focus();
  }

  button.addEventListener("click", () => (sheet.hidden ? aplOpen() : aplClose(true)));
  sheet.addEventListener("keydown", event => {
    if (event.key === "Escape") { event.preventDefault(); aplClose(true); return; }
    // Arrows move through the grid as through ArcGIS's: three to a row.
    const links = [...sheet.querySelectorAll("a")];
    const at = links.indexOf(document.activeElement);
    if (at < 0) return;
    if (event.key === "Home" || event.key === "End") {
      event.preventDefault();
      links[event.key === "Home" ? 0 : links.length - 1].focus();
      return;
    }
    const step = { ArrowRight: 1, ArrowLeft: -1, ArrowDown: 3, ArrowUp: -3 }[event.key];
    if (!step) return;
    const rtl = getComputedStyle(sheet).direction === "rtl" && Math.abs(step) === 1 ? -1 : 1;
    const to = at + step * rtl;
    if (to >= 0 && to < links.length) { event.preventDefault(); links[to].focus(); }
  });
  button.addEventListener("keydown", event => { if (event.key === "Escape") aplClose(true); });
  sheet.addEventListener("focusout", event => {
    if (!sheet.contains(event.relatedTarget) && event.relatedTarget !== button) aplClose(false);
  });
  document.addEventListener("click", event => {
    if (!sheet.hidden && !sheet.contains(event.target) && !wrap.contains(event.target)) aplClose(false);
  });
  sheet.addEventListener("click", event => { if (event.target.closest("a")) aplClose(false); });
  window.addEventListener("resize", () => { if (!sheet.hidden) aplPosition(); });
  window.addEventListener("scroll", () => { if (!sheet.hidden) aplPosition(); }, true);

  aplShowFor();

  // ------------------------------------------------------------------------------- arriving at Content with ?app=

  if (!aplAsked || !document.getElementById("userMenu")) return;
  const aplSay = (words, kind) => { if (typeof toast === "function") toast(words, kind); };

  /** The address without ?app, so Back and a reload do not press the controls again. */
  function aplForget() {
    const url = new URL(location.href);
    url.searchParams.delete("app");
    history.replaceState(history.state, "", url.pathname + url.search + url.hash);
  }

  /** What each app presses once Content is there: true when done, false to look again. */
  const APL_ARRIVE = {
    fieldmaps: () => {
      const facet = aplFacet("Web map");
      // Present, not shown: on a phone the filters are in a sheet that is closed.
      if (!facet) return false;
      if (!facet.checked) facet.click();
      const words = "Choose a map. Its Settings has its tasks and offline areas for ArcGIS Field Maps; the forms its layers show are set in the Map Viewer.";
      aplSay(words, "info");
      return true;
    },
  };

  const aplFacet = type => [...document.querySelectorAll("[data-kind-facet]")]
    .find(e => e.dataset.kindFacet.toLowerCase() === type.toLowerCase()) || null;

  const arrive = APL_ARRIVE[aplAsked];
  if (!arrive) { aplForget(); return; }
  const started = Date.now();
  (function aplTry() {
    if (document.documentElement.dataset.surface === "studio" && /^\/studio\/content\/?$/.test(location.pathname) && arrive()) {
      aplForget();
      return;
    }
    if (Date.now() - started > 20000) {
      aplForget();
      // Signed in, and the control is not on Content: this reader may not make items, or has no maps to choose. A
      // reader still at the sign-in is told nothing; the app is one click away again once they are in.
      // eslint-disable-next-line no-undef -- console.js's, shared through the classic scripts' one namespace.
      if (typeof whoNow !== "undefined" && whoNow) {
        aplSay("There is no web map in your content to choose.");
      }
      return;
    }
    setTimeout(aplTry, 200);
  })();
})();
