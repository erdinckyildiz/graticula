/*
  Organization › Settings › General › Banner and access notices — ADR-382.

  What every page of Studio shows above itself, and what somebody accepts before going on: a notice for people who are not
  signed in and one for members. Stored by PUT /admin/settings/notices; every page reads them from org-notices.js. Classic
  script beside console.js, so every name here starts with "nt" (one namespace for all of them).
*/
(function (root) {
  "use strict";

  /** The contrast ratio of two colours given as [r, g, b]. */
  function ntContrast(a, b) {
    const lin = c => { const s = c / 255; return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4); };
    const of = c => 0.2126 * lin(c[0]) + 0.7152 * lin(c[1]) + 0.0722 * lin(c[2]);
    const la = of(a), lb = of(b);
    return (Math.max(la, lb) + 0.05) / (Math.min(la, lb) + 0.05);
  }

  const ntRgb = hex => [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16));

  /** The most characters each field takes, as the server has it. */
  const NT_MOST = { ntBannerText: 300, ntAnonTitle: 100, ntAnonText: 10000, ntMemberTitle: 100, ntMemberText: 10000 };

  /** What is said of a text that is too long; nothing of one that is not. Never cut: a notice without its end says something else. */
  const ntLong = (id, text, n = String) => text.length > NT_MOST[id]
    ? `This is ${n(text.length)} characters long. The most is ${n(NT_MOST[id])}.` : "";

  /** What is missing from a draft, or too long in it, a field each: what is turned on needs its words. */
  function ntMissing(draft) {
    const said = [];
    if (draft.banner.enabled && !draft.banner.text) said.push({ field: "ntBannerText", text: "Write what the banner says." });
    for (const [key, id] of [["anonymous", "ntAnon"], ["members", "ntMember"]]) {
      if (!draft[key].enabled) continue;
      if (!draft[key].title) said.push({ field: id + "Title", text: "Give the notice a title." });
      if (!draft[key].text) said.push({ field: id + "Text", text: "Write what the notice says." });
    }
    for (const [id, text] of [["ntBannerText", draft.banner.text], ["ntAnonTitle", draft.anonymous.title], ["ntAnonText", draft.anonymous.text],
      ["ntMemberTitle", draft.members.title], ["ntMemberText", draft.members.text]]) {
      const long = ntLong(id, text || "", ntCount);
      if (long) said.push({ field: id, text: long });
    }
    return said;
  }

  const ntCount = n => n.toLocaleString();
  const pure = { ntContrast, ntRgb, ntMissing };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  const $ = id => document.getElementById(id);
  let ntSaved = "";

  function ntSay(text, bad) {
    $("ntSays").textContent = text || "";
    $("ntSays").classList.toggle("bad-inline", !!bad);
  }

  /** A stored colour as the colour box takes one: #abc and a CSS name are #rrggbb there. */
  function ntHex(colour) {
    const brush = document.createElement("canvas").getContext("2d");
    brush.fillStyle = "#000000";
    brush.fillStyle = colour;
    return /^#[0-9a-f]{6}$/.test(brush.fillStyle) ? brush.fillStyle : "#000000";
  }

  const ntNotice = id => ({ enabled: $(id + "On").checked, title: $(id + "Title").value.trim(), text: $(id + "Text").value.trim(),
    buttons: $(id + "Buttons").value });

  const ntDraft = () => ({
    banner: { enabled: $("ntBannerOn").checked, text: $("ntBannerText").value.trim(), bgColor: $("ntBannerBg").value, fontColor: $("ntBannerFont").value },
    anonymous: ntNotice("ntAnon"), members: ntNotice("ntMember"),
  });

  function ntFill(r) {
    $("ntBannerOn").checked = r.banner.enabled;
    $("ntBannerText").value = r.banner.text;
    $("ntBannerBg").value = ntHex(r.banner.bgColor);
    $("ntBannerFont").value = ntHex(r.banner.fontColor);
    for (const [key, id] of [["anonymous", "ntAnon"], ["members", "ntMember"]]) {
      $(id + "On").checked = r[key].enabled;
      $(id + "Title").value = r[key].title;
      $(id + "Text").value = r[key].text;
      $(id + "Buttons").value = r[key].buttons;
    }
    ntSaved = JSON.stringify(ntDraft());
  }

  function ntBad(id, text) {
    const input = $(id), said = $(input.getAttribute("aria-describedby").split(" ")[0]);
    if (text) input.setAttribute("aria-invalid", "true"); else input.removeAttribute("aria-invalid");
    said.textContent = text;
    said.hidden = !text;
  }

  function ntDraw() {
    const draft = ntDraft();
    for (const [on, box] of [["ntBannerOn", "ntBannerMore"], ["ntAnonOn", "ntAnonMore"], ["ntMemberOn", "ntMemberMore"]]) $(box).hidden = !$(on).checked;
    const preview = $("ntPreview");
    preview.textContent = draft.banner.text;
    preview.hidden = !draft.banner.text;
    preview.style.background = draft.banner.bgColor;
    preview.style.color = draft.banner.fontColor;
    const ratio = ntContrast(ntRgb(draft.banner.bgColor), ntRgb(draft.banner.fontColor));
    const low = ratio < 4.5 ? "These two colours are too close: many people cannot read text in them. Choose a darker or a lighter one." : "";
    if ($("ntContrast").textContent !== low) $("ntContrast").textContent = low;
    const dirty = JSON.stringify(draft) !== ntSaved;
    $("ntSave").disabled = !dirty;
    $("ntDirty").hidden = !dirty;
    if (dirty) root.addEventListener("beforeunload", ntGuard); else root.removeEventListener("beforeunload", ntGuard);
  }

  /** A notice can be pages long: leaving with one half written asks first. */
  const ntGuard = event => event.preventDefault();

  /** Shows the card to whoever may change it, read from the server; the others see General without it. */
  async function ntLoad(mayManage) {
    const card = $("orgNoticesCard");
    if (!card) return;
    // Another screen and back: what was being written is still here.
    if (mayManage && ntSaved && JSON.stringify(ntDraft()) !== ntSaved) { card.hidden = false; return; }
    card.hidden = true;
    ntSay("");
    if (!mayManage) return;
    try {
      ntFill(await api("/admin/settings/notices"));
      ntDraw();
      card.hidden = false;
    } catch {
      card.hidden = true;
    }
  }

  async function ntSave() {
    const button = $("ntSave"), draft = ntDraft();
    if (button.disabled || button.getAttribute("aria-busy")) return;
    for (const id of ["ntBannerText", "ntAnonTitle", "ntAnonText", "ntMemberTitle", "ntMemberText"]) ntBad(id, "");
    const missing = ntMissing(draft);
    if (missing.length) {
      for (const m of missing) ntBad(m.field, m.text);
      ntSay("");
      $(missing[0].field).focus();
      return;
    }
    // Not turned off while it is sent: a refusal must find the cursor where it was.
    button.setAttribute("aria-busy", "true");
    try {
      ntFill(await api("/admin/settings/notices", { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify(draft) }));
      ntSay(draft.banner.enabled || draft.anonymous.enabled || draft.members.enabled
        ? "Saved. People see the change on the next page they open." : "Saved. Nothing is shown now.");
      // Save turns itself off; the cursor goes to the sentence that says what happened.
      $("ntSays").focus();
    } catch (e) {
      ntSay(e.message || String(e), true);
    } finally {
      button.removeAttribute("aria-busy");
      ntDraw();
    }
  }

  function ntWire() {
    const card = $("orgNoticesCard");
    if (!card) return;
    for (const event of ["input", "change"]) card.addEventListener(event, e => {
      if (NT_MOST[e.target.id]) ntBad(e.target.id, ntLong(e.target.id, e.target.value.trim(), ntCount));
      ntSay("");
      ntDraw();
    });
    $("ntSave").addEventListener("click", ntSave);
  }

  root.ntLoad = ntLoad;
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", ntWire);
  else ntWire();
})(typeof window !== "undefined" ? window : globalThis);
