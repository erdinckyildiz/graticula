/*
  Studio's sections behind a Menu button where the bar hides them — D-509, 2026-12-10. The dashboard page has had one
  since its first design review (2026-11-24); the map viewer (webmap.html) and the scene viewer (scene.html) hid
  Studio's sections at 900 px and below and left only the brand link to Content, so a reader on a phone could not reach
  Map, Scene or Groups without going back to Content first.

  The menu is built from the page's own `#studioNav` each time it opens, so a section a page reveals later — the
  Organization link, shown to an administrator once the session is read — is in it too. It closes on Escape (focus back
  on its button), on a click outside it, when focus leaves it (Tab past its last link), and when a section is chosen.

  Its own file, every name in it starts with `stm`, and it adds its own style: Studio's classic scripts share one
  namespace, and the two pages have their own style sheets.
*/
"use strict";

(function stmInstall() {
  const bar = document.getElementById("studioBar");
  const nav = document.getElementById("studioNav");
  const end = bar && bar.querySelector(".end");
  if (!bar || !nav || !end || document.getElementById("stmMenu")) return;

  const style = document.createElement("style");
  style.textContent = `
    #stmMenu { display: none; position: relative; flex: none; }
    #stmMenu > summary { list-style: none; cursor: pointer; min-height: 36px; display: flex; align-items: center; gap: 6px;
      padding: 0 10px; border: 1px solid var(--control-edge, var(--rule)); border-radius: var(--round, 4px); color: var(--ink); }
    #stmMenu > summary::-webkit-details-marker { display: none; }
    #stmMenu .sheet { position: absolute; right: 0; top: calc(100% + 6px); z-index: 60; min-width: 200px; display: flex;
      flex-direction: column; background: var(--surface, #fff); border: 1px solid var(--rule-strong, var(--rule));
      border-radius: var(--round, 4px); box-shadow: var(--float, 0 8px 24px rgba(0,0,0,.18)); padding: 6px 0; }
    #stmMenu .sheet a { padding: 10px 16px; color: var(--ink); text-decoration: none; min-height: 44px; display: flex;
      align-items: center; }
    #stmMenu .sheet a:hover { background: var(--surface-2, rgba(0,0,0,.04)); }
    #stmMenu .sheet a[aria-current="page"] { font-weight: 650; color: var(--accent-ink); }
    @media (max-width: 900px) {
      #stmMenu { display: block; }
      /* The menu holds Content; the scene page's separate Content link gave way to it. */
      #studioBar .end #backContent { display: none !important; }
    }
    @media (max-width: 340px) { #stmMenu > summary .word { display: none; } }
  `;
  document.head.appendChild(style);

  const menu = document.createElement("details");
  menu.id = "stmMenu";
  menu.innerHTML = `<summary aria-label="Studio menu"><svg viewBox="0 0 24 24" width="18" height="18" fill="none"
      stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true" focusable="false"><path d="M3 6h18M3 12h18M3 18h18"/></svg>
      <span class="word">Menu</span></summary><nav class="sheet" aria-label="Studio"></nav>`;
  end.appendChild(menu);
  const sheet = menu.querySelector(".sheet");
  const summary = menu.querySelector("summary");

  function stmFill() {
    sheet.textContent = "";
    for (const link of nav.querySelectorAll("a")) {
      if (link.hidden) continue;
      const copy = link.cloneNode(true);
      copy.removeAttribute("id");
      sheet.appendChild(copy);
    }
  }
  stmFill();
  menu.addEventListener("toggle", () => { if (menu.open) stmFill(); });

  document.addEventListener("click", event => {
    if (menu.open && !menu.contains(event.target)) menu.open = false;
  });
  // Tabbing out of the open sheet closes it, so it does not stay open over the page behind the focus.
  menu.addEventListener("focusout", event => {
    if (menu.open && event.relatedTarget && !menu.contains(event.relatedTarget)) menu.open = false;
  });
  document.addEventListener("keydown", event => {
    if (event.key !== "Escape" || !menu.open) return;
    menu.open = false;
    summary.focus();
    event.preventDefault();
  });
})();
