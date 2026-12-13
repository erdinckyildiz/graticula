/*
  Organization › Settings › Theme — ADR-350: the bar's colour, the buttons' colour and the logo of this organization's
  Studio, read and written through `GET`/`PUT /admin/settings/theme`. The server checks everything again and computes
  the colours it draws from the two chosen here (OrganizationTheme.cs); this page checks the one rule an administrator
  can break — the buttons' colour against white — before Save, so the refusal is a sentence beside the colour and not
  after the round trip.

  Its own file, and every name in it starts with `ot`: Studio's classic scripts share one namespace. Choosing a preset
  or a colour changes the preview only; Save stores it and reloads the page's theme stylesheet, so the page itself is
  the confirmation. Sentences arrive in regions with aria-live that are on the page before them.
*/
(function (root) {
  "use strict";

  /** A #rrggbb colour as three channels, or null. */
  function otParse(hex) {
    const m = /^#([0-9a-f]{6})$/i.exec(String(hex || "").trim());
    if (!m) return null;
    const v = parseInt(m[1], 16);
    return [(v >> 16) & 255, (v >> 8) & 255, v & 255];
  }

  /** WCAG's relative luminance. */
  function otLuminance(rgb) {
    const lin = c => { const s = c / 255; return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4); };
    return 0.2126 * lin(rgb[0]) + 0.7152 * lin(rgb[1]) + 0.0722 * lin(rgb[2]);
  }

  /** The contrast ratio of two #rrggbb colours. */
  function otContrast(a, b) {
    const la = otLuminance(otParse(a)), lb = otLuminance(otParse(b));
    return (Math.max(la, lb) + 0.05) / (Math.min(la, lb) + 0.05);
  }

  /** White or the light theme's ink on a ground, whichever reads better — as the server chooses. */
  const otInkOn = ground => (otContrast("#ffffff", ground) >= otContrast("#101826", ground) ? "#ffffff" : "#101826");

  /** Why the buttons' colour would be refused, or "" when it passes: white text and links in it need 4.5:1. */
  function otActionProblem(action) {
    if (!otParse(action)) return "Choose a colour.";
    const ratio = otContrast(action, "#ffffff");
    return ratio >= 4.5 ? ""
      : `This colour is ${ratio.toFixed(1)}:1 against white, and white button text and links in it need 4.5:1. Choose a darker colour.`;
  }

  /** Whether a draft differs from what is saved. */
  const otDirty = (saved, draft) => !!saved && !!draft && (saved.palette !== draft.palette
    || (draft.palette === "custom" && (saved.header !== draft.header || saved.action !== draft.action))
    || !!draft.logo || !!draft.removeLogo);

  /** The request Save sends for a draft. */
  function otRequest(draft) {
    const body = { palette: draft.palette };
    if (draft.palette === "custom") { body.header = draft.header; body.action = draft.action; }
    if (draft.logo) body.logo = draft.logo;
    if (draft.removeLogo) body.removeLogo = true;
    return body;
  }

  const pure = { otParse, otContrast, otInkOn, otActionProblem, otDirty, otRequest };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }
  root.GraticulaOrgTheme = pure;

  const $ = id => document.getElementById(id);
  const say = word => (typeof GraticulaI18n !== "undefined" && GraticulaI18n.t ? GraticulaI18n.t(word) : word);
  let otSaved = null;
  let otDraft = null;
  let otPresetList = [];
  let otLogoTurn = 0;

  /** The presets' names in this page's words, so the language files carry them; the server's name is the fallback. */
  const OT_NAMES = { graticula: "Graticula", forest: "Forest", navy: "Navy", charcoal: "Charcoal", custom: "Custom" };
  const otName = p => say(OT_NAMES[p.key] || p.name);

  function otSay(id, text, refusal = false) {
    const el = $(id);
    if (!el) return;
    el.textContent = "";
    el.classList.toggle("bad-inline", refusal);
    // Emptied first, so the same sentence twice is announced twice.
    if (text) setTimeout(() => { el.textContent = text; }, 30);
  }

  /** The two colours a draft draws with: its preset's, or its own. */
  function otColours(draft) {
    const preset = otPresetList.find(p => p.key === draft.palette);
    return preset ? { header: preset.header, action: preset.action } : { header: draft.header, action: draft.action };
  }

  function otDrawPresets() {
    $("otPresets").innerHTML = otPresetList.concat([{ key: "custom", name: "Custom" }]).map(p => `
      <label class="otpreset">
        <input type="radio" name="otPalette" value="${p.key}"${p.key === otDraft.palette ? " checked" : ""}>
        ${p.header ? `<span class="otswatch" aria-hidden="true"><i style="background:${p.header}"></i><i style="background:${p.action}"></i></span>` : `<span class="otswatch otswatch-custom" aria-hidden="true"></span>`}
        <span>${otName(p)}${p.key === "graticula" ? ` <span class="hint">· ${say("Default")}</span>` : ""}</span>
      </label>`).join("");
  }

  function otDraw() {
    const { header, action } = otColours(otDraft);
    const custom = otDraft.palette === "custom";
    $("otCustom").hidden = !custom;
    $("otHeader").value = header;
    $("otAction").value = action;
    $("otHeaderHex").textContent = header;
    $("otActionHex").textContent = action;
    const problem = custom ? otActionProblem(action) : "";
    $("otActionCheck").textContent = problem;
    $("otActionCheck").classList.toggle("bad-inline", !!problem);
    $("otAction").toggleAttribute("aria-invalid", !!problem);

    // The preview draws with the same choices the server makes: the text on the bar is white or ink, whichever reads.
    const preview = $("otPreview");
    const ink = otInkOn(header);
    preview.style.setProperty("--otbar", header);
    preview.style.setProperty("--otbar-ink", ink);
    preview.style.setProperty("--otaction", action);
    preview.style.setProperty("--oton", otContrast(action, header) >= 3 ? action : ink);
    const logo = otDraft.removeLogo ? "" : otDraft.logo || otSaved.logo || "";
    $("otPreviewLogo").hidden = !logo;
    if (logo) $("otPreviewLogo").src = logo; else $("otPreviewLogo").removeAttribute("src");
    $("otPreviewMark").hidden = !!logo;
    const name = otName(otPresetList.find(p => p.key === otDraft.palette) || { key: "custom", name: "Custom" });
    $("otPreviewSays").textContent = `Preview of ${name}: the bar ${header}, buttons and links ${action}.`;

    const now = otSaved.logo && !otDraft.removeLogo;
    $("otLogoNow").hidden = !(otDraft.logo || now);
    if (otDraft.logo || now) $("otLogoNow").src = otDraft.logo || otSaved.logo;
    $("otLogoRemove").hidden = !(otDraft.logo || now);
    const dirty = otDirty(otSaved, otDraft);
    $("otSave").disabled = !dirty || !!problem;
    $("otDiscard").disabled = !dirty;
  }

  async function otLoad() {
    const form = $("otForm");
    if (!form) return;
    form.hidden = true;
    otSay("otSays", "");
    try {
      const r = await api("/admin/settings/theme");
      otPresetList = r.presets || [];
      otSaved = { palette: r.palette, header: r.header, action: r.action, logo: r.logo || "" };
      otDraft = { palette: r.palette, header: r.header, action: r.action, logo: "", removeLogo: false };
      otDrawPresets();
      otDraw();
      form.hidden = false;
    } catch (e) {
      otSay("otSays", e.message || String(e), true);
    }
  }

  /** The page's own theme stylesheet asked for again, so what was saved is what the page now wears. */
  function otReloadStylesheet() {
    const link = document.querySelector('link[href^="org-theme.css"], link[href^="/studio/org-theme.css"]');
    if (link) link.href = `org-theme.css?t=${Date.now()}`;
  }

  async function otSave(event) {
    event?.preventDefault();
    if ($("otSave").disabled) return;
    $("otSave").disabled = true;
    $("otSave").setAttribute("aria-busy", "true");
    try {
      const r = await api("/admin/settings/theme", {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(otRequest(otDraft)),
      });
      otSaved = { palette: r.palette, header: r.header, action: r.action, logo: r.logo || "" };
      otDraft = { palette: r.palette, header: r.header, action: r.action, logo: "", removeLogo: false };
      otReloadStylesheet();
      otDrawPresets();
      otDraw();
      otSay("otLogoState", "");
      otSay("otSays", say("Saved. Members see the new theme the next time they open a page."));
      // Save is off again once saved; the cursor goes to the sentence that says what happened, not to nowhere.
      $("otSays").setAttribute("tabindex", "-1");
      $("otSays").focus();
    } catch (e) {
      otSay("otSays", e.message || String(e), true);
      otDraw();
    } finally {
      $("otSave").removeAttribute("aria-busy");
    }
  }

  function otWire() {
    const form = $("otForm");
    if (!form) return;
    form.addEventListener("submit", otSave);
    $("otPresets").addEventListener("change", e => {
      if (e.target.name !== "otPalette") return;
      const was = otColours(otDraft);
      otDraft.palette = e.target.value;
      // Custom starts from the colours on screen, so it is a change from them rather than from nothing.
      if (otDraft.palette === "custom") { otDraft.header = was.header; otDraft.action = was.action; }
      otSay("otSays", "");
      otDraw();
    });
    for (const [id, key] of [["otHeader", "header"], ["otAction", "action"]]) {
      $(id).addEventListener("input", e => { otDraft[key] = e.target.value; otSay("otSays", ""); otDraw(); });
    }
    $("otLogoPick").addEventListener("click", () => $("otLogoFile").click());
    $("otLogoFile").addEventListener("change", e => {
      const file = e.target.files[0];
      const turn = ++otLogoTurn;
      e.target.value = "";
      if (!file) return;
      if (!["image/png", "image/jpeg", "image/webp"].includes(file.type)) {
        otSay("otLogoState", say("Choose a PNG, JPEG or WebP image."), true);
        return;
      }
      if (file.size > 256 * 1024) {
        otSay("otLogoState", say("That image is larger than 256 KB."), true);
        return;
      }
      const reader = new FileReader();
      reader.onload = () => {
        if (turn !== otLogoTurn) return;
        otDraft.logo = String(reader.result);
        otDraft.removeLogo = false;
        otSay("otLogoState", `${file.name} chosen. Save the theme to use it.`);
        otDraw();
      };
      reader.onerror = () => { if (turn === otLogoTurn) otSay("otLogoState", say("The image could not be read."), true); };
      reader.readAsDataURL(file);
    });
    $("otLogoRemove").addEventListener("click", () => {
      ++otLogoTurn;
      if (otDraft.logo) otDraft.logo = "";
      else otDraft.removeLogo = true;
      otSay("otLogoState", say("The logo will be removed when you save."));
      otDraw();
      $("otLogoPick").focus();
    });
    $("otDiscard").addEventListener("click", () => {
      ++otLogoTurn;
      otDraft = { ...otSaved, logo: "", removeLogo: false };
      otSay("otLogoState", "");
      otSay("otSays", "");
      otDrawPresets();
      otDraw();
      // Discard turns itself off; the cursor goes back to the theme that is chosen again.
      document.querySelector("#otPresets input:checked")?.focus();
    });
  }

  root.otLoad = otLoad;
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", otWire);
  else otWire();
})(typeof window !== "undefined" ? window : globalThis);
