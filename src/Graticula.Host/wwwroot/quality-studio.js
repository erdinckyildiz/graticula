/*
  New item › Data quality check — ADR-403 §5.7: a title, kept as an item; then its rules open. Its own file, with prefixed names,
  because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);

  function qsHeaders() {
    let token = null;
    try { token = sessionStorage.getItem("gis-token"); } catch { /* private mode */ }
    return { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) };
  }

  function qsDraw() {
    $("addItemTitle").textContent = "New data quality check";
    $("addItemBody").innerHTML = `
      <div class="stacked"><label for="qsTitle">Title</label>
        <input type="text" id="qsTitle" maxlength="250" autocomplete="off" dir="auto"></div>
      <p class="hint">Next you write its rules: which layer, and what has to be true of it. Its first run makes a layer and a map for what it finds.</p>`;
    $("addItemFoot").innerHTML = `
      <p class="hint footsays" id="qsSays" role="status" aria-live="polite"></p>
      <button type="button" class="ghost" id="qsBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="qsCancel">Cancel</button>
      <button type="button" class="primary" id="qsCreate">Create and open</button>`;
    $("qsTitle").focus();
    $("qsTitle").addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); if (!$("qsCreate").disabled) qsCreate($("qsCreate")); } });
    $("qsTitle").addEventListener("input", qsWell);
  }
  function qsWell() { $("qsTitleWhy")?.remove(); $("qsTitle").removeAttribute("aria-invalid"); $("qsTitle").removeAttribute("aria-describedby"); }

  async function qsCreate(button) {
    const title = $("qsTitle").value.trim(), says = $("qsSays");
    qsWell();
    if (!title) {
      const why = Object.assign(document.createElement("p"), { className: "bad-inline", id: "qsTitleWhy", textContent: "Give the check a title." });
      $("qsTitle").after(why);
      $("qsTitle").setAttribute("aria-invalid", "true");
      $("qsTitle").setAttribute("aria-describedby", why.id);
      $("qsTitle").focus();
      return;
    }
    button.disabled = true;
    says.classList.remove("bad-inline");
    says.textContent = "Creating…";
    try {
      const me = await (await fetch("/rest/whoami", { headers: qsHeaders() })).json();
      if (!me || !me.authenticated || !me.name) throw new Error("you are not signed in");
      const form = new FormData();
      for (const [k, v] of Object.entries({ f: "json", type: "Data Quality Check", title, text: JSON.stringify({ rules: [] }) })) form.append(k, v);
      const response = await fetch(`/sharing/rest/content/users/${encodeURIComponent(me.name)}/addItem`, { method: "POST", headers: qsHeaders(), body: form });
      const made = await response.json().catch(() => null);
      if (!response.ok || !made || made.error || !made.id) throw new Error((made && made.error && made.error.message) || `${response.status}`);
      location.assign(`/studio/quality.html?id=${encodeURIComponent(made.id)}#rules`);
    } catch (e) {
      says.textContent = `The check was not created: ${String(e.message).replace(/\.+$/, "")}.`;
      says.classList.add("bad-inline");
      button.disabled = false;
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindQuality, #qsBack, #qsCancel, #qsCreate") : null;
    if (!t) return;
    if (t.id === "kindQuality") qsDraw();
    else if (t.id === "qsBack") { if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } } // eslint-disable-line no-undef
    else if (t.id === "qsCancel") $("addItem").close();
    else qsCreate(t);
  });
})();
