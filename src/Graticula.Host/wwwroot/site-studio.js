/*
  New item › Site — ADR-386 §5.8. A title, an address and the groups whose items the site holds; then a site with a
  banner and a gallery, kept as a draft beside an empty item, and the builder opens on it. Its own file, with prefixed
  names, because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const S = window.GraticulaSite;
  const tl = s => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(s) : s);
  let own = false;      // the address was typed, so the title no longer writes it

  function siHeaders() {
    let token = null;
    try { token = sessionStorage.getItem("gis-token"); } catch { /* private mode */ }
    return { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) };
  }
  async function siPost(path, body) {
    const response = await fetch(`/sharing/rest/content/users/${path}`, { method: "POST", headers: siHeaders(), body });
    const answer = await response.json().catch(() => null);
    if (!response.ok || !answer || answer.error || answer.success === false) throw new Error((answer && answer.error && answer.error.message) || `${response.status}`);
    return answer;
  }

  function siDraw() {
    own = false;
    $("addItemTitle").textContent = "New site";
    $("addItemBody").innerHTML = `
      <div class="stacked"><label for="siTitle">Title</label>
        <input type="text" id="siTitle" maxlength="250" autocomplete="off" aria-describedby="siSays"></div>
      <div class="stacked"><label for="siName">Web address</label>
        <input type="text" id="siName" maxlength="60" autocomplete="off" autocapitalize="off" spellcheck="false" dir="ltr" aria-describedby="siWhole">
        <p class="hint" id="siWhole" translate="no" dir="ltr">${location.origin}/sites/</p></div>
      <fieldset class="newkinds"><legend>Groups whose items the site holds</legend>
        <p class="hint">Choose at least one for the site's search to find anything. You can change them later.</p>
        <div id="siGroups"><p class="hint">Reading your groups…</p></div></fieldset>
      <p class="hint">It opens in the builder, and nobody else sees it until you publish and share it.</p>`;
    $("addItemFoot").innerHTML = `
      <p class="hint footsays" id="siSays" role="status" aria-live="polite"></p>
      <button type="button" class="ghost" id="siBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="siCancel">Cancel</button>
      <button type="button" class="primary" id="siCreate">Create and design</button>`;
    const whole = () => { $("siWhole").textContent = `${location.origin}/sites/${$("siName").value.trim()}`; };
    $("siTitle").focus();
    $("siTitle").addEventListener("input", () => { if (!own) { $("siName").value = S.slug($("siTitle").value).slice(0, 60).replace(/-+$/, ""); whole(); siWell($("siName")); } });
    $("siName").addEventListener("input", () => { own = !!$("siName").value; whole(); });
    for (const input of [$("siTitle"), $("siName")]) {
      input.addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); if (!$("siCreate").disabled) siCreate($("siCreate")); } });
      input.addEventListener("input", () => siWell(input));
    }
    fetch("/sharing/rest/community/self?f=json", { headers: siHeaders() }).then(r => r.json()).then(me => {
      const box = $("siGroups"), groups = ((me && me.groups) || []).slice().sort((a, b) => String(a.title).localeCompare(String(b.title)));
      if (!box) return;
      box.replaceChildren(...(groups.length ? groups.map(g => {
        const label = document.createElement("label"), tick = document.createElement("input"), name = document.createElement("bdi");
        label.className = "check"; tick.type = "checkbox"; tick.name = "siGroup"; tick.value = g.id; name.textContent = g.title; name.setAttribute("translate", "no");
        label.append(tick, " ", name);
        return label;
      }) : [Object.assign(document.createElement("p"), { className: "hint", textContent: "You are not in a group yet. Make one in Studio under Groups." })]));
    }).catch(() => { const box = $("siGroups"); if (box) box.innerHTML = '<p class="hint">Your groups could not be read. Choose them in the builder.</p>'; });
  }

  function siWell(input) {
    if (!input.hasAttribute("aria-invalid")) return;
    input.removeAttribute("aria-invalid");
    input.setAttribute("aria-describedby", input.id === "siName" ? "siWhole" : "siSays");
    $(`${input.id}Why`)?.remove();
  }
  /** Beside the field, which takes the focus: the foot of a low window's dialog is out of sight from there. */
  function siWrong(input, words) {
    siWell(input);
    input.insertAdjacentHTML("afterend", `<p class="bad-inline" id="${input.id}Why">${words}</p>`);
    input.setAttribute("aria-describedby", `${input.id}Why`);
    input.setAttribute("aria-invalid", "true");
    input.focus();
  }

  async function siCreate(button) {
    const says = $("siSays"), title = $("siTitle").value.trim(), name = $("siName").value.trim();
    if (!title) { siWrong($("siTitle"), "Give the site a title."); return; }
    if (S.nameWhy(name)) { siWrong($("siName"), "Use small letters, digits and hyphens, and begin and end with a letter or a digit."); return; }
    button.disabled = true;
    says.classList.remove("bad-inline");
    says.textContent = "Creating…";
    try {
      const had = await fetch(`/studio/sites/${encodeURIComponent(name)}.json`, { headers: siHeaders() });
      if (had.ok) { says.textContent = ""; button.disabled = false; siWrong($("siName"), "Another site has this address."); return; }
      const me = await (await fetch("/rest/whoami", { headers: siHeaders() })).json();
      if (!me || !me.authenticated || !me.name) throw new Error("you are not signed in");
      const user = encodeURIComponent(me.name), draft = `draft-${Date.now()}.json`, groups = [...document.querySelectorAll('input[name="siGroup"]:checked')].map(i => i.value);
      const made = await siPost(`${user}/addItem`, new URLSearchParams({ f: "json", type: "Site Application", title, url: `${location.origin}/sites/${name}`, typeKeywords: S.keywords([], { site: true, name, draft: true }).join(","), text: "{}" }));
      if (!made.id) throw new Error("no item was made");
      const file = new FormData();
      file.append("f", "json");
      file.append("fileName", draft);
      file.append("file", new Blob([JSON.stringify(S.blank("site", title, { name, groups, say: tl }))], { type: "application/json" }), draft);
      // The builder starts an empty site by itself, so a draft that could not be kept costs the groups and no more.
      await siPost(`${user}/items/${encodeURIComponent(made.id)}/addResources`, file).catch(() => {});
      location.assign(`/studio/site.html?id=${encodeURIComponent(made.id)}#mode=edit`);
    } catch (e) {
      says.textContent = `The site was not created: ${String(e.message).replace(/\.+$/, "")}. Try again, or check that you are still signed in.`;
      says.classList.add("bad-inline");
      button.disabled = false;
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindSite, #siBack, #siCancel, #siCreate") : null;
    if (!t) return;
    if (t.id === "kindSite") siDraw();
    else if (t.id === "siBack") { if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } } // eslint-disable-line no-undef
    else if (t.id === "siCancel") $("addItem").close();
    else siCreate(t);
  });
})();
