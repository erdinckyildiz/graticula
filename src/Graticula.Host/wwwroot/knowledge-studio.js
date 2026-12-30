/*
  New item › Knowledge graph — ADR-388 §5.6. Types to begin with, or none, kept as an item; then its types open, where data is
  loaded too. Its own file, with prefixed names, because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const words = s => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(s) : s);

  function ksHeaders() {
    let token = null;
    try { token = sessionStorage.getItem("gis-token"); } catch { /* private mode */ }
    return { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) };
  }

  /** The types a graph begins with, called as the reader's language calls them. */
  function ksGraph(from) {
    const K = window.GraticulaKnowledge, g = { entityTypes: [], relationshipTypes: [], charts: [] }, names = () => [...g.entityTypes, ...g.relationshipTypes].map(t => t.name);
    const properties = all => { const made = []; for (const [label, type = "text", options] of all) made.push({ name: K.nameOf(words(label), made.map(p => p.name), "value"), label: words(label), type, options: (options || []).map(words) }); return made; };
    const entity = (label, all, key = true) => { const p = properties(all), t = { name: K.nameOf(words(label), names()), label: words(label), title: p[0].name, properties: p }; p[0].required = true; if (key) t.key = p[0].name; g.entityTypes.push(t); return t.name; };
    const tie = (label, a, b, all = []) => g.relationshipTypes.push({ name: K.nameOf(words(label), names()), label: words(label), from: [a], to: [b], properties: properties(all) });
    if (from === "people") {
      const person = entity("Person", [["Name"], ["Role"], ["Telephone"], ["Page", "link"]]), organization = entity("Organization", [["Name"], ["Address"], ["Map location", "place"]]), happening = entity("Event", [["Name"], ["Day", "date"], ["What happened", "long"], ["Map location", "place"]]);
      tie("Works for", person, organization, [["Start date", "date"]]); tie("Knows", person, person); tie("Took part in", person, happening);
    } else if (from === "assets") {
      const asset = entity("Asset", [["Code"], ["Kind"], ["Installation date", "date"], ["State", "choice", ["Good", "Worn", "Broken"]], ["Map location", "place"]]), area = entity("District", [["Name"], ["Map location", "place"]]), report = entity("Report", [["Title"], ["Written", "datetime"], ["Text", "long"]], false);
      tie("Feeds", asset, asset); tie("Is in", asset, area); tie("Is about", report, asset);
    }
    return K.written(g);
  }

  function ksDraw() {
    $("addItemTitle").textContent = "New knowledge graph";
    $("addItemBody").innerHTML = `
      <div class="stacked"><label for="ksTitle">Title</label>
        <input type="text" id="ksTitle" maxlength="250" autocomplete="off" dir="auto"></div>
      <fieldset class="newkinds"><legend>Start from</legend>
        <label class="newkind"><input type="radio" name="ksFrom" value="none" checked><span><b>Nothing</b><span class="hint">Load a layer or a table to make its first type, or write the types yourself.</span></span></label>
        <label class="newkind"><input type="radio" name="ksFrom" value="people"><span><b>People and organizations</b><span class="hint">Who works where, who knows whom, and what they took part in.</span></span></label>
        <label class="newkind"><input type="radio" name="ksFrom" value="assets"><span><b>A network of assets</b><span class="hint">What feeds what, where it stands, and the reports about it.</span></span></label>
      </fieldset>
      <p class="hint">Its types can all be changed. Whoever you share the item with sees everything in it.</p>`;
    $("addItemFoot").innerHTML = `
      <p class="hint footsays" id="ksSays" role="status" aria-live="polite"></p>
      <button type="button" class="ghost" id="ksBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="ksCancel">Cancel</button>
      <button type="button" class="primary" id="ksCreate">Create and open</button>`;
    $("ksTitle").focus();
    $("ksTitle").addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); if (!$("ksCreate").disabled) ksCreate($("ksCreate")); } });
    $("ksTitle").addEventListener("input", ksWell);
  }
  function ksWell() { $("ksTitleWhy")?.remove(); $("ksTitle").removeAttribute("aria-invalid"); $("ksTitle").removeAttribute("aria-describedby"); }

  async function ksCreate(button) {
    const title = $("ksTitle").value.trim(), says = $("ksSays"), from = (document.querySelector('input[name="ksFrom"]:checked') || {}).value || "none";
    ksWell();
    if (!title) {
      const why = Object.assign(document.createElement("p"), { className: "bad-inline", id: "ksTitleWhy", textContent: "Give the knowledge graph a title." });
      $("ksTitle").after(why);
      $("ksTitle").setAttribute("aria-invalid", "true");
      $("ksTitle").setAttribute("aria-describedby", why.id);
      $("ksTitle").focus();
      return;
    }
    button.disabled = true;
    says.classList.remove("bad-inline");
    says.textContent = "Creating…";
    try {
      const me = await (await fetch("/rest/whoami", { headers: ksHeaders() })).json();
      if (!me || !me.authenticated || !me.name) throw new Error("you are not signed in");
      const form = new FormData();
      for (const [k, v] of Object.entries({ f: "json", type: "Knowledge Graph", title, text: JSON.stringify(ksGraph(from)) })) form.append(k, v);
      const response = await fetch(`/sharing/rest/content/users/${encodeURIComponent(me.name)}/addItem`, { method: "POST", headers: ksHeaders(), body: form });
      const made = await response.json().catch(() => null);
      if (!response.ok || !made || made.error || !made.id) throw new Error((made && made.error && made.error.message) || `${response.status}`);
      location.assign(`/studio/knowledge.html?id=${encodeURIComponent(made.id)}#types`);
    } catch (e) {
      says.textContent = `The knowledge graph was not created: ${String(e.message).replace(/\.+$/, "")}.`;
      says.classList.add("bad-inline");
      button.disabled = false;
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindKnowledge, #ksBack, #ksCancel, #ksCreate") : null;
    if (!t) return;
    if (t.id === "kindKnowledge") ksDraw();
    else if (t.id === "ksBack") { if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } } // eslint-disable-line no-undef
    else if (t.id === "ksCancel") $("addItem").close();
    else ksCreate(t);
  });
})();
