/*
  The scene viewer's words for a hosted 3D Tiles layer whose tiles are glTF 1.0 — D-546, ADR-278 condition 1. The SDK
  loads such a layer and draws nothing; the server reads the archive and says so (`contentWarning` on its document).

  The header's status gets one clause; the layer's row a short note, described to a screen reader; and the layer's
  Properties the notice the item page shows, with a link there for the fix (UX review 2026-12-10). Its own file, and
  every name in it starts with `sctz`: the viewer's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  const sctzEscape = value => String(value ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" })[c]);

  /** The header's one clause: just added, or found in a scene that was opened. */
  function sctzStatus(title, opened) {
    return `${title || "The layer"} ${opened ? "is in this scene" : "is added"} but will not draw: its tiles are glTF 1.0.`;
  }

  /** The item a hosted 3D Tiles layer's address belongs to, or null. */
  function sctzItemOf(url) {
    return /\/rest\/services\/hosted\/([0-9a-f]{32})\/3DTilesServer/i.exec(url || "")?.[1] || null;
  }

  /** The row's note and the hidden sentence its button is described by; `k` is the row's escaped layer id. */
  function sctzRowNote(k) {
    return {
      note: ` · <span class="lnote">glTF 1.0, not drawn</span>`,
      described: `sctz-${k}`,
      hidden: `<span class="sr-only" id="sctz-${k}">Its tiles are glTF 1.0; open Properties for the fix.</span>`,
    };
  }

  const sctzIcon = `<svg class="ico" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"
    stroke-linejoin="round" aria-hidden="true" focusable="false"><path d="M12 3 2 21h20L12 3z"/><path d="M12 10v5M12 18v.01"/></svg>`;

  /** The notice at the top of the layer's Properties, the item page's own, with a link to that page for the fix. */
  function sctzNoticeHtml(layer) {
    if (!layer?.__contentWarning) return "";
    const item = sctzItemOf(layer.url);
    return `<div class="sctz-notice" role="note">${sctzIcon}<p><b>This layer will not draw in a scene.</b> Its tiles use
      glTF 1.0, which Scene Viewer cannot draw.${item ? ` <a href="/studio/#/item/${sctzEscape(item)}">Open its item page for the fix</a>.` : ""}</p></div>`;
  }

  const pure = { sctzStatus, sctzItemOf, sctzRowNote, sctzNoticeHtml };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }
  Object.assign(root, pure);
})(typeof globalThis !== "undefined" ? globalThis : this);
