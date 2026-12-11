/*
 * The rich-text editor of a pop-up's text element — D-619.
 *
 * ArcGIS Map Viewer edits a text element in a rich-text editor; Studio's Pop-up panel had a textarea that took HTML. This
 * is a small editor over the same property: a contenteditable surface with a toolbar for what popup-elements.js's
 * sanitizer keeps (bold, italic, underline, lists, links), writing `text` through the textarea it sits beside, so the
 * designer's input handling, its draft and its dirty mark are the textarea's as before. "Edit HTML" shows that textarea
 * for whoever writes HTML. Whatever the surface holds is passed through the sanitizer before it is written, and a paste
 * is sanitized before it is inserted, so the editor can write nothing the pop-up would not draw.
 *
 * A classic script: every name here starts with `wmrt`, because classic scripts share one namespace.
 */

/** The commands the toolbar offers: [command, label, key, the text of the button]. */
const WMRT_COMMANDS = [
  ["bold", "Bold", "b", "B"],
  ["italic", "Italic", "i", "I"],
  ["underline", "Underline", "u", "U"],
  ["insertUnorderedList", "Bulleted list", "", "• List"],
  ["insertOrderedList", "Numbered list", "", "1. List"],
];

/**
 * What the surface holds, as the text element's `text`: sanitized, with the empty paragraph a browser leaves behind
 * removed, so an emptied editor writes "" rather than `<div><br></div>`.
 */
function wmrtText(html, sanitize) {
  const clean = String(sanitize(String(html ?? ""))).trim();
  const bare = clean.replace(/<br>/g, "").replace(/<(div|p)><\/\1>/g, "").replace(/&nbsp;|\s/g, "");
  return bare === "" ? "" : clean;
}

/** Whether an address may be a link here: the sanitizer's own rule, http, https or mailto. */
function wmrtLinkable(address) {
  return /^(https?:\/\/\S+|mailto:\S+@\S+)$/i.test(String(address ?? "").trim());
}

/** The editor's markup, for the text element `i` of layer `k`, around the textarea `areaMarkup` (id `${id}`). */
function wmrtMarkup(id, label, value, areaMarkup, hint, sanitize) {
  // One Tab stop for the whole toolbar, the arrows moving within it (WAI-ARIA toolbar pattern, design review).
  const buttons = WMRT_COMMANDS.map(([cmd, name, key, text], n) =>
    `<button type="button" class="tiny wmrt-${cmd}" data-wmrt-cmd="${cmd}" data-wmrt-for="${id}" aria-pressed="false"
      tabindex="${n === 0 ? 0 : -1}" aria-label="${name}${key ? ` (Ctrl+${key.toUpperCase()})` : ""}" title="${name}">${text}</button>`).join("");
  return `<label class="lkind" id="${id}-label" for="${id}-rich">${label}</label>
    <div class="pd-rte" data-wmrt="${id}">
      <div class="pd-rtebar" role="toolbar" aria-label="Format the text" aria-controls="${id}-rich">
        ${buttons}
        <button type="button" class="tiny" data-wmrt-cmd="link" data-wmrt-for="${id}" tabindex="-1" aria-expanded="false" aria-controls="${id}-linkrow">Link</button>
        <button type="button" class="tiny" data-wmrt-cmd="unlink" data-wmrt-for="${id}" tabindex="-1">Remove link</button>
        <button type="button" class="tiny" data-wmrt-cmd="html" data-wmrt-for="${id}" tabindex="-1" aria-pressed="false">Edit HTML</button>
      </div>
      <div class="pd-rtelink row" id="${id}-linkrow" hidden>
        <label class="lkind" for="${id}-url">Link address</label>
        <input type="url" id="${id}-url" placeholder="https://" autocomplete="off" data-focus="${id}-url" aria-describedby="${id}-linksays">
        <button type="button" class="tiny" data-wmrt-cmd="linkAdd" data-wmrt-for="${id}">Add link</button>
        <button type="button" class="tiny ghost" data-wmrt-cmd="linkCancel" data-wmrt-for="${id}">Cancel</button>
        <p class="pd-rtesays" id="${id}-linksays" role="status" aria-live="polite"></p>
      </div>
      <div class="pd-rich" id="${id}-rich" contenteditable="true" role="textbox" aria-multiline="true"
        aria-labelledby="${id}-label"${hint ? ` aria-describedby="${id}-hint"` : ""} data-wmrt-rich="${id}" data-focus="${id}-rich">${sanitize(value)}</div>
      <div class="pd-rtehtml" hidden>${areaMarkup}</div>
    </div>
    ${hint ? `<p class="lkind" id="${id}-hint">${hint}</p>` : ""}`;
}

/** The range last selected inside each surface, by id, so a toolbar button or an insert acts where the reader was. */
const wmrtRanges = new Map();

function wmrtSurface(id) { return document.getElementById(`${id}-rich`); }
function wmrtArea(id) { return document.getElementById(id); }
function wmrtSanitize() { return window.GraticulaPopupElements.sanitize; }

/** Writes the surface into the textarea and tells the designer, as typing into the textarea would. */
function wmrtSync(id) {
  const rich = wmrtSurface(id);
  const area = wmrtArea(id);
  if (!rich || !area) return;
  const text = wmrtText(rich.innerHTML, wmrtSanitize());
  if (area.value === text) return;
  area.value = text;
  area.dispatchEvent(new Event("input", { bubbles: true }));
}

/** Puts the caret back where it was in the surface, focusing it. */
function wmrtRestore(id) {
  const rich = wmrtSurface(id);
  if (!rich) return null;
  rich.focus({ preventScroll: true });
  const range = wmrtRanges.get(id);
  if (range && rich.contains(range.commonAncestorContainer)) {
    const selection = window.getSelection();
    selection.removeAllRanges();
    selection.addRange(range);
  }
  return rich;
}

/** The toolbar's pressed states, from where the caret is. */
function wmrtStates(id) {
  for (const button of document.querySelectorAll(`[data-wmrt-for="${CSS.escape(id)}"][data-wmrt-cmd]`)) {
    const cmd = button.dataset.wmrtCmd;
    if (!WMRT_COMMANDS.some(c => c[0] === cmd)) continue;
    let on = false;
    try { on = document.queryCommandState(cmd); } catch { on = false; }
    button.setAttribute("aria-pressed", on ? "true" : "false");
  }
}

/** Inserts `{name}` where the caret was in the surface; answers false when the HTML view is showing or there is no surface. */
function wmrtInsert(id, token) {
  const rich = wmrtSurface(id);
  if (!rich || rich.hidden) return false;
  wmrtRestore(id);
  document.execCommand("insertText", false, token);
  wmrtSync(id);
  return true;
}

/** Shows the HTML view or the editor; the side being left is written into the other first. */
function wmrtToggleHtml(id, button) {
  const rich = wmrtSurface(id);
  const area = wmrtArea(id);
  const box = area && area.closest(".pd-rtehtml");
  if (!rich || !area || !box) return;
  const showHtml = box.hidden;
  if (showHtml) {
    wmrtSync(id);
    box.hidden = false;
    rich.hidden = true;
    area.focus();
  } else {
    rich.innerHTML = wmrtSanitize()(area.value);
    box.hidden = true;
    rich.hidden = false;
    // What the HTML view held is written as the editor draws it: a script typed there is not kept (design review).
    wmrtSync(id);
    rich.focus();
  }
  button.setAttribute("aria-pressed", showHtml ? "true" : "false");
  for (const other of document.querySelectorAll(`.pd-rtebar [data-wmrt-for="${CSS.escape(id)}"][data-wmrt-cmd]`)) {
    if (other !== button) other.disabled = showHtml;
  }
  // The toolbar's one Tab stop stays on a button that can be pressed.
  wmrtRove(button);
  const row = document.getElementById(`${id}-linkrow`);
  if (row) row.hidden = true;
}

function wmrtLinkRow(id, open) {
  const row = document.getElementById(`${id}-linkrow`);
  const opener = document.querySelector(`[data-wmrt-for="${CSS.escape(id)}"][data-wmrt-cmd="link"]`);
  if (!row) return;
  row.hidden = !open;
  if (opener) opener.setAttribute("aria-expanded", open ? "true" : "false");
  const says = document.getElementById(`${id}-linksays`);
  if (says) { says.textContent = ""; says.classList.remove("bad"); }
  if (open) {
    const url = document.getElementById(`${id}-url`);
    if (url) { url.value = ""; url.removeAttribute("aria-invalid"); url.focus(); }
  } else if (opener) opener.focus();
}

function wmrtAddLink(id) {
  const url = document.getElementById(`${id}-url`);
  const says = document.getElementById(`${id}-linksays`);
  const address = (url && url.value || "").trim();
  if (!wmrtLinkable(address)) {
    if (url) { url.setAttribute("aria-invalid", "true"); url.focus(); }
    if (says) { says.classList.add("bad"); says.textContent = "Type an address that starts with https:// or http://, or mailto: and an email address."; }
    return;
  }
  const range = wmrtRanges.get(id);
  const rich = wmrtRestore(id);
  if (!rich) return;
  if (!range || range.collapsed) document.execCommand("insertHTML", false, `<a href="${address.replace(/"/g, "&quot;")}">${address.replace(/</g, "&lt;")}</a>`);
  else document.execCommand("createLink", false, address);
  wmrtSync(id);
  wmrtLinkRow(id, false);
  rich.focus();
}

/** Makes `button` the toolbar's one Tab stop. */
function wmrtRove(button) {
  const bar = button && button.closest(".pd-rtebar");
  if (!bar) return;
  for (const b of bar.querySelectorAll("button")) b.tabIndex = b === button ? 0 : -1;
}

/**
 * Remove link acts on the link the caret is in, not only on a selection: `unlink` alone does nothing with nothing selected,
 * and splits a link when part of it is (design review). The whole link is selected first.
 */
function wmrtUnlink(id) {
  const rich = wmrtSurface(id);
  const selection = window.getSelection();
  if (!rich || !selection || selection.rangeCount === 0) return;
  const node = selection.anchorNode;
  const link = node && (node.nodeType === 1 ? node : node.parentElement)?.closest("a");
  if (link && rich.contains(link)) {
    const range = document.createRange();
    range.selectNodeContents(link);
    selection.removeAllRanges();
    selection.addRange(range);
  }
  document.execCommand("unlink", false, null);
}

/**
 * A list made out of a paragraph is left inside it by the browser, `<p><ol>…</ol></p>`, which HTML cannot hold — a pop-up
 * draws empty paragraphs round it (design review). Each such list is moved out, the paragraph's text before it kept
 * before it and after it after it; an emptied paragraph goes.
 */
function wmrtUnwrapLists(rich) {
  for (const list of [...rich.querySelectorAll("p > ul, p > ol")]) {
    const p = list.parentElement;
    const after = document.createElement("p");
    while (list.nextSibling) after.appendChild(list.nextSibling);
    p.after(list);
    if (after.textContent.trim() || after.querySelector("img, br + *")) list.after(after);
    if (!p.textContent.trim() && !p.querySelector("img")) p.remove();
  }
}

if (typeof document !== "undefined") {
  document.addEventListener("keydown", event => {
    const button = event.target instanceof Element ? event.target.closest(".pd-rtebar button") : null;
    if (!button || !["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
    const all = [...button.closest(".pd-rtebar").querySelectorAll("button")].filter(b => !b.disabled);
    const at = all.indexOf(button);
    const next = event.key === "Home" ? all[0] : event.key === "End" ? all[all.length - 1]
      : all[(at + (event.key === "ArrowRight" ? 1 : -1) + all.length) % all.length];
    if (!next) return;
    event.preventDefault();
    wmrtRove(next);
    next.focus();
  });

  document.addEventListener("click", event => {
    const button = event.target instanceof Element ? event.target.closest("[data-wmrt-cmd]") : null;
    if (!button) return;
    const id = button.dataset.wmrtFor;
    const cmd = button.dataset.wmrtCmd;
    if (cmd === "html") { wmrtToggleHtml(id, button); return; }
    if (cmd === "link") { wmrtRove(button); wmrtLinkRow(id, true); return; }
    if (cmd === "linkCancel") { wmrtLinkRow(id, false); return; }
    if (cmd === "linkAdd") { wmrtAddLink(id); return; }
    wmrtRove(button);
    const rich = wmrtRestore(id);
    if (cmd === "unlink") wmrtUnlink(id);
    else document.execCommand(cmd, false, null);
    if (rich && (cmd === "insertUnorderedList" || cmd === "insertOrderedList")) wmrtUnwrapLists(rich);
    wmrtSync(id);
    wmrtStates(id);
  });

  // The toolbar's buttons keep the caret in the surface: a mousedown on one would otherwise take the selection away.
  document.addEventListener("mousedown", event => {
    if (event.target instanceof Element && event.target.closest(".pd-rtebar [data-wmrt-cmd]")) event.preventDefault();
  });

  document.addEventListener("input", event => {
    const rich = event.target instanceof Element ? event.target.closest("[data-wmrt-rich]") : null;
    if (rich) wmrtSync(rich.dataset.wmrtRich);
  });

  document.addEventListener("keydown", event => {
    const t = event.target;
    if (t instanceof HTMLInputElement && t.id.endsWith("-url") && t.closest(".pd-rtelink")) {
      const id = t.id.slice(0, -"-url".length);
      if (event.key === "Enter") { event.preventDefault(); wmrtAddLink(id); }
      else if (event.key === "Escape") { event.preventDefault(); event.stopPropagation(); wmrtLinkRow(id, false); }
    }
  });

  document.addEventListener("selectionchange", () => {
    const selection = document.getSelection();
    if (!selection || selection.rangeCount === 0) return;
    const node = selection.anchorNode;
    const rich = node && (node.nodeType === 1 ? node : node.parentElement)?.closest?.("[data-wmrt-rich]");
    if (!rich) return;
    wmrtRanges.set(rich.dataset.wmrtRich, selection.getRangeAt(0).cloneRange());
    wmrtStates(rich.dataset.wmrtRich);
  });

  // A paste keeps only what the pop-up draws: HTML through the sanitizer, anything else as text.
  document.addEventListener("paste", event => {
    const rich = event.target instanceof Element ? event.target.closest("[data-wmrt-rich]") : null;
    if (!rich || !event.clipboardData) return;
    event.preventDefault();
    const html = event.clipboardData.getData("text/html");
    if (html) document.execCommand("insertHTML", false, wmrtSanitize()(html.replace(/<!--(Start|End)Fragment-->/g, "")));
    else document.execCommand("insertText", false, event.clipboardData.getData("text/plain"));
    wmrtSync(rich.dataset.wmrtRich);
  });
}

if (typeof module !== "undefined" && module.exports) module.exports = { wmrtText, wmrtLinkable, wmrtMarkup, WMRT_COMMANDS };
