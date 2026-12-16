/*
  Organization › Settings › General › Language and number format — ADR-351.

  The language and number format a member sees until they choose their own in My profile, and what the sign-in page
  and public forms are shown in. Stored by PUT /admin/settings/locale; every page reads it from org-locale.js before
  i18n.js. Classic script beside console.js, so every name here starts with "ol" (one namespace for all of them).
*/
(function (root) {
  "use strict";

  const OL_SAMPLES = { comma: "1,234.5", dot: "1.234,5", space: "1 234,5" };

  /** The body a Save sends: both values, "auto" for the browser's. */
  function olRequest(draft) {
    return { language: draft.language || "auto", numbers: draft.numbers || "auto" };
  }

  function olDirty(saved, draft) {
    return !!saved && !!draft && (saved.language !== draft.language || saved.numbers !== draft.numbers);
  }

  const pure = { olRequest, olDirty };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  const $ = id => document.getElementById(id);
  const say = word => (typeof GraticulaI18n !== "undefined" && GraticulaI18n.t ? GraticulaI18n.t(word) : word);
  let olSaved = null;

  function olSay(text, bad) {
    const p = $("olSays");
    if (!p) return;
    p.textContent = text || "";
    p.classList.toggle("bad-inline", !!bad);
  }

  function olOption(select, value, text, own) {
    const option = document.createElement("option");
    option.value = value;
    option.textContent = text;
    // A language's own name and a sample number read the same in every language.
    if (own) {
      option.setAttribute("translate", "no");
      if (own !== true) option.setAttribute("lang", own);
    }
    select.appendChild(option);
  }

  function olFill(r) {
    const names = (typeof GraticulaI18n !== "undefined" && GraticulaI18n.languages) || {};
    const language = $("olLanguage");
    const numbers = $("olNumbers");
    language.textContent = "";
    numbers.textContent = "";
    olOption(language, "auto", say("Each member's browser language"));
    for (const code of r.languages || []) olOption(language, code, names[code] || code, code);
    olOption(numbers, "auto", say("The language's own"));
    for (const style of r.numberStyles || []) olOption(numbers, style, OL_SAMPLES[style] || style, true);
    language.value = r.language || "auto";
    numbers.value = r.numbers || "auto";
  }

  /**
   * A member's own choice in My profile wins over this default, and the administrator is a member: whoever set
   * English here and kept Turkish for themselves saw nothing change and thought the setting broken (owner,
   * 2026-12-16). The card says so, and offers to drop the browser's own choice.
   */
  function olMine() {
    const box = $("olMine");
    if (!box || typeof GraticulaI18n === "undefined" || !GraticulaI18n.chosen) return;
    const mine = GraticulaI18n.chosen();
    box.hidden = mine === "auto";
    if (mine === "auto") return;
    const name = (GraticulaI18n.languages || {})[mine] || mine;
    $("olMineSays").textContent = GraticulaI18n.t(
      "This browser keeps its own language, {0}, chosen in My profile, so these pages stay in it whatever is set here.", name);
  }

  function olDraft() {
    return { language: $("olLanguage").value, numbers: $("olNumbers").value };
  }

  function olDraw() {
    $("olSave").disabled = !olDirty(olSaved, olDraft());
  }

  /** Shows the card to whoever may change it, read from the server; the others see General without it. */
  async function olLoad(mayManage) {
    const card = $("orgLocaleCard");
    if (!card) return;
    card.hidden = true;
    olSay("");
    if (!mayManage) return;
    try {
      const r = await api("/admin/settings/locale");
      olFill(r);
      olSaved = { language: r.language || "auto", numbers: r.numbers || "auto" };
      olDraw();
      olMine();
      card.hidden = false;
    } catch (e) {
      // A reader without the privilege is answered 403: the card stays away rather than saying so.
      card.hidden = true;
    }
  }

  async function olSave() {
    if ($("olSave").disabled) return;
    $("olSave").disabled = true;
    $("olSave").setAttribute("aria-busy", "true");
    try {
      const r = await api("/admin/settings/locale", {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(olRequest(olDraft())),
      });
      olSaved = { language: r.language || "auto", numbers: r.numbers || "auto" };
      olSay(say("Saved. Members who have not chosen their own see it the next time they open a page."));
      // Save turns itself off; the cursor goes to the sentence that says what happened.
      $("olSays").focus();
    } catch (e) {
      olSay(e.message || String(e), true);
    } finally {
      $("olSave").removeAttribute("aria-busy");
      olDraw();
    }
  }

  function olWire() {
    if (!$("orgLocaleCard")) return;
    $("olLanguage").addEventListener("change", () => { olSay(""); olDraw(); });
    $("olNumbers").addEventListener("change", () => { olSay(""); olDraw(); });
    $("olSave").addEventListener("click", olSave);
    $("olFollow")?.addEventListener("click", () => GraticulaI18n.setLanguage("auto"));
  }

  root.olLoad = olLoad;
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", olWire);
  else olWire();
})(typeof window !== "undefined" ? window : globalThis);
