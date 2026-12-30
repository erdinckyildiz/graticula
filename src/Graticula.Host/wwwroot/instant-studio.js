/*
  New item › Instant app — ADR-384 §5.7. A template, a title and the map or scene the app shows; the item is a Web
  Mapping Application with Instant Apps' own keywords and address, and its settings open beside a preview. Its own file,
  with prefixed names, because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const I = window.GraticulaInstant;
  const esc = s => String(s).replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
  let sources = [], turn = 0, wait = 0;

  function isHeaders() {
    let token = null;
    try { token = sessionStorage.getItem("gis-token"); } catch { /* private mode */ }
    return { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) };
  }
  const chosen = () => (document.querySelector('input[name="isTemplate"]:checked') || {}).value || "basic";

  function isDraw() {
    $("addItemTitle").textContent = "New instant app";
    $("addItemBody").innerHTML = `
      <div class="stacked"><label for="isTitle">Title</label>
        <input type="text" id="isTitle" maxlength="250" autocomplete="off" aria-describedby="isSays"></div>
      <fieldset class="newkinds tall"><legend>Template</legend>
        ${I.GROUPS.map(([name, keys], g) => `<div class="newgroup" role="group" aria-labelledby="isGroup${g}"><p class="newgroupname" id="isGroup${g}">${esc(name)}</p>${keys.map(k => `<label class="newkind"><input type="radio" name="isTemplate" value="${esc(k)}"${k === "basic" ? " checked" : ""}><span class="newsketch">${I.sketchOf(k)}</span><span><b>${esc(I.TEMPLATES[k].name)}</b><span class="hint">${esc(I.TEMPLATES[k].says)}</span></span></label>`).join("")}</div>`).join("")}
      </fieldset>
      <div class="stacked" id="isSourceBox"><label for="isFind">Find a map or a scene</label>
        <input type="search" id="isFind" autocomplete="off">
        <label for="isSource">Map or scene it shows</label>
        <select id="isSource" aria-describedby="isFound"></select>
        <p class="hint" id="isFound" role="status"></p></div>
      <p class="hint" id="isLater" hidden>You choose what it shows in its settings.</p>`;
    $("addItemFoot").innerHTML = `
      <p class="hint footsays" id="isSays" role="status" aria-live="polite"></p>
      <button type="button" class="ghost" id="isBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="isCancel">Cancel</button>
      <button type="button" class="primary" id="isCreate">Create and configure</button>`;
    $("isTitle").focus();
    $("isTitle").addEventListener("input", clearRefusal);
    $("isSource").addEventListener("change", clearRefusal);
    $("isFind").addEventListener("input", () => { clearTimeout(wait); wait = setTimeout(isLook, 250); });
    // The arrows go through the templates; what is looked for changes only with the kind of thing they show.
    for (const r of document.querySelectorAll('input[name="isTemplate"]')) r.addEventListener("change", () => { const now = String(I.templateDef(chosen()).of); if (now !== looked) isLook(); });
    isLook();
  }

  function clearRefusal() {
    for (const id of ["isTitle", "isSource"]) { $(id).removeAttribute("aria-invalid"); $(id).setAttribute("aria-describedby", id === "isTitle" ? "isSays" : "isFound"); }
    $("isWhy")?.remove();
    if ($("isSays").classList.contains("bad-inline")) { $("isSays").classList.remove("bad-inline"); $("isSays").textContent = ""; }
  }

  /** The maps, or the scenes, the chosen template can show. */
  let looked = "";
  async function isLook() {
    const def = I.templateDef(chosen()), of = def.of;
    looked = String(of);
    const single = of.includes("map") || of.includes("scene");
    $("isSourceBox").hidden = !single;
    $("isLater").hidden = single;
    if (!single) return;
    const me = ++turn, kept = $("isSource").value, words = $("isFind").value.replace(/["()]/g, " ").trim();
    const types = [of.includes("map") && "Web Map", of.includes("scene") && "Web Scene"].filter(Boolean);
    try {
      const q = `(${types.map(x => `type:"${x}"`).join(" OR ")})${words ? ` ${words}` : ""}`;
      const answer = await (await fetch(`/sharing/rest/search?${new URLSearchParams({ f: "json", num: "100", sortField: "modified", sortOrder: "desc", q })}`, { headers: isHeaders() })).json();
      if (me !== turn || !$("isSource")) return;
      sources = (answer.results || []).filter(x => types.includes(x.type));
      $("isSource").innerHTML = `<option value="">Choose one</option>` + sources.map(x => `<option value="${esc(x.id)}" translate="no">${esc(x.title || x.id)}${types.length > 1 && x.type === "Web Scene" ? " (3D)" : ""}</option>`).join("");
      if (sources.some(x => x.id === kept)) $("isSource").value = kept;
      $("isFound").textContent = sources.length ? (words ? (sources.length === 1 ? "1 item matches." : `${sources.length} items match.`) : "") : words ? "Nothing matches." : of.includes("map") ? "There is no map yet. Make one in the map viewer first." : "There is no scene yet. Make one in the scene viewer first.";
    } catch { if (me === turn && $("isFound")) $("isFound").textContent = "The maps could not be read."; }
  }

  async function isCreate(button) {
    const says = $("isSays"), title = $("isTitle").value.trim(), template = chosen();
    const single = !$("isSourceBox").hidden, source = sources.find(x => x.id === $("isSource").value);
    // Beside the field it is about, which takes the focus: the foot of a low window's dialog is out of sight from there.
    const refuse = (id, words) => {
      clearRefusal();
      const why = document.createElement("p");
      why.id = "isWhy"; why.className = "bad-inline"; why.textContent = words;
      $(id).after(why);
      $(id).setAttribute("aria-describedby", "isWhy"); $(id).setAttribute("aria-invalid", "true"); $(id).focus();
    };
    if (!title) { refuse("isTitle", "Give the app a title."); return; }
    if (single && !source) { refuse("isSource", "Choose the map or the scene the app shows."); return; }
    button.disabled = true;
    says.classList.remove("bad-inline");
    says.textContent = "Creating…";
    try {
      const me = await (await fetch("/rest/whoami", { headers: isHeaders() })).json();
      if (!me || !me.authenticated || !me.name) throw new Error("you are not signed in");
      const post = async (path, fields) => {
        const r = await fetch(`/sharing/rest/content/users/${encodeURIComponent(me.name)}/${path}`, { method: "POST", headers: isHeaders(), body: new URLSearchParams({ f: "json", ...fields }) });
        const a = await r.json().catch(() => null);
        if (!r.ok || !a || a.error || a.success === false) throw new Error((a && a.error && a.error.message) || `${r.status}`);
        return a;
      };
      const values = { title, ...(source ? (source.type === "Web Scene" ? { webscene: source.id, type: "webscene" } : { webmap: source.id }) : {}) };
      const made = await post("addItem", { type: "Web Mapping Application", title, typeKeywords: I.keywordsFor(template).join(","), url: location.origin + I.addressFor(template, "new"),
        text: JSON.stringify(I.write(null, { template, values, publish: false })) });
      if (!made.id) throw new Error("no item was made");
      // The address names the item, which has an id only once it is made.
      await post(`items/${encodeURIComponent(made.id)}/update`, { url: location.origin + I.addressFor(template, made.id) });
      location.assign(`/studio/experience.html?id=${encodeURIComponent(made.id)}#mode=edit`);
    } catch (e) {
      says.textContent = `The app was not created: ${String(e.message).replace(/\.+$/, "")}. Try again, or check that you are still signed in.`;
      says.classList.add("bad-inline");
      button.disabled = false;
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindInstantApp, #isBack, #isCancel, #isCreate") : null;
    if (!t) return;
    if (t.id === "kindInstantApp") isDraw();
    else if (t.id === "isBack") { if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } } // eslint-disable-line no-undef
    else if (t.id === "isCancel") $("addItem").close();
    else isCreate(t);
  });
})();
