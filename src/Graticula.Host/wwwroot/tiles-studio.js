/*
  A 3D Tiles archive's item page — D-546, ADR-278 condition 1: when the server finds glTF 1.0 in the archive's tiles, which
  the scene viewer's SDK loads and does not draw, the page says so under its head, with what upgrades it. Whoever
  manages the item gets the steps and Replace file; anyone else is told who can fix it. Also the address of a hosted 3D
  layer (a 3D Tiles archive's tileset.json, a scene layer package's SceneServer) with Copy, as the hosted page has.

  Its own file, and every name in it starts with `tz`: Studio's classic scripts share one namespace. The commands are
  3d-tiles-tools' own, as its README gives them (https://github.com/CesiumGS/3d-tiles-tools#readme): `convert` reads
  a .3tz into a folder and back, and `upgrade --targetVersion 1.1` upgrades a tileset and its tiles.
*/
(function (root) {
  "use strict";

  const tzEscape = value => String(value ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" })[c]);

  /** Whether the server found tiles the scene will not draw in this item. */
  const tzWarned = doc => !!doc && doc.kind === "3tz" && !!doc.contentWarning;

  /** The archive's file name as a command can carry it unquoted, or a stand-in. */
  const tzFileName = doc => /^[\w.-]+\.3tz$/i.test(doc?.fileName || "") ? doc.fileName : "archive.3tz";

  /**
   * The three commands, in order: the archive opened into a folder, its tileset and tiles upgraded to 3D Tiles 1.1, and
   * the folder packed again. The first is added to the two the review gave because `upgrade` is documented on a
   * tileset JSON and the reader holds a .3tz (INFERRED).
   */
  function tzCommands(doc) {
    return [
      `npx 3d-tiles-tools convert -i ${tzFileName(doc)} -o unpacked`,
      "npx 3d-tiles-tools upgrade -i unpacked/tileset.json -o upgraded --targetVersion 1.1",
      "npx 3d-tiles-tools convert -i upgraded -o upgraded.3tz",
    ];
  }

  /** A hosted 3D layer's service address, or null for an item that has none. */
  function tzServiceUrl(doc, origin) {
    if (!doc?.id) return null;
    const base = `${origin}/rest/services/hosted/${encodeURIComponent(doc.id)}`;
    return doc.kind === "3tz" ? `${base}/3DTilesServer/tileset.json` : doc.kind === "slpk" ? `${base}/SceneServer` : null;
  }

  const tzIcon = `<svg class="ico" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"
    stroke-linejoin="round" aria-hidden="true" focusable="false"><path d="M12 3 2 21h20L12 3z"/><path d="M12 10v5M12 18v.01"/></svg>`;

  /** The notice under the page head; empty for an item that will draw. */
  function tzNoticeHtml(doc) {
    if (!tzWarned(doc)) return "";
    const lead = `<b id="docTilesWarningLead">This layer will not draw in a scene.</b> Its tiles use glTF 1.0, which Scene
      Viewer cannot draw.`;
    if (!doc.manages) {
      return `<div class="factornotice tz-notice" role="note" id="docTilesWarning" aria-labelledby="docTilesWarningLead">${tzIcon}
        <div class="tz-body"><p>${lead} Ask the owner${doc.owner ? `, ${tzEscape(doc.owner)},` : ""} to upgrade it.</p></div></div>`;
    }
    const steps = tzCommands(doc).map((command, i) => `
      <li><code>${tzEscape(command)}</code>
        <button type="button" class="tiny" data-copy="${tzEscape(command)}" data-copied="The command is on the clipboard."
          data-tz-focus="copy${i}" aria-label="Copy the command of step ${i + 1}">Copy</button></li>`).join("");
    return `<div class="factornotice tz-notice" role="note" id="docTilesWarning" aria-labelledby="docTilesWarningLead">${tzIcon}
      <div class="tz-body">
        <p>${lead} Upgrade the archive to 3D Tiles 1.1 with the free 3d-tiles-tools, then replace this file.</p>
        <ol class="tz-steps">${steps}</ol>
        <p class="tz-acts"><button type="button" class="primary" data-tz-replace data-tz-focus="replace">Replace file</button></p>
      </div></div>`;
  }

  /** The address row of the item information, with Copy; empty for an item that is not a hosted 3D layer. */
  function tzUrlRow(doc, origin) {
    const url = tzServiceUrl(doc, origin ?? root.location?.origin ?? "");
    if (!url) return "";
    return `<dt>URL</dt><dd><div class="urlrow">
        <input type="text" id="docServiceUrl" readonly value="${tzEscape(url)}" title="${tzEscape(url)}" aria-label="The layer's address">
        <button type="button" class="tiny" data-copy="${tzEscape(url)}" data-copied="The address is on the clipboard."
          aria-label="Copy the layer's address">Copy</button></div></dd>`;
  }

  const pure = { tzWarned, tzCommands, tzServiceUrl, tzNoticeHtml, tzUrlRow };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  /** Draws the notice into its box, keeping the focus on the control that had it when the page is drawn again. */
  function tzNotice(doc, box) {
    if (!box) return;
    const had = box.contains(document.activeElement) ? document.activeElement.dataset?.tzFocus : null;
    const html = tzNoticeHtml(doc);
    box.innerHTML = html;
    box.hidden = !html;
    if (had) box.querySelector(`[data-tz-focus="${had}"]`)?.focus();
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#docTzNotice [data-tz-replace]") : null;
    if (!t) return;
    // The page's own Replace file, which chooses the file, sends it and says what came of it.
    document.getElementById("docReplace")?.click();
  });

  root.GraticulaTilesStudio = { ...pure, tzNotice, tzUrlRow: doc => tzUrlRow(doc, root.location.origin) };
})(typeof globalThis !== "undefined" ? globalThis : this);
