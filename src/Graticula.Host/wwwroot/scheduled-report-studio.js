/*
  New item › Report — ADR-404 §5.6: a title, kept as an item; then its contents open. Its own file, with prefixed names,
  because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);

  function rsHeaders() {
    let token = null;
    try { token = sessionStorage.getItem("gis-token"); } catch { /* private mode */ }
    return { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) };
  }

  function rsDraw() {
    $("addItemTitle").textContent = "New report";
    $("addItemBody").innerHTML = `
      <div class="stacked"><label for="rsTitle">Title</label>
        <input type="text" id="rsTitle" maxlength="250" autocomplete="off" dir="auto"></div>
      <p class="hint">Next you choose what it shows: numbers, charts, tables and maps. Then when it is made, and to whom it is sent as a PDF.</p>`;
    $("addItemFoot").innerHTML = `
      <p class="hint footsays" id="rsSays" role="status" aria-live="polite"></p>
      <button type="button" class="ghost" id="rsBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="rsCancel">Cancel</button>
      <button type="button" class="primary" id="rsCreate">Create and open</button>`;
    $("rsTitle").focus();
    $("rsTitle").addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); if (!$("rsCreate").disabled) rsCreate($("rsCreate")); } });
    $("rsTitle").addEventListener("input", rsWell);
  }
  function rsWell() { $("rsTitleWhy")?.remove(); $("rsTitle").removeAttribute("aria-invalid"); $("rsTitle").removeAttribute("aria-describedby"); }

  async function rsCreate(button) {
    const title = $("rsTitle").value.trim(), says = $("rsSays");
    rsWell();
    if (!title) {
      const why = Object.assign(document.createElement("p"), { className: "bad-inline", id: "rsTitleWhy", textContent: "Give the report a title." });
      $("rsTitle").after(why);
      $("rsTitle").setAttribute("aria-invalid", "true");
      $("rsTitle").setAttribute("aria-describedby", why.id);
      $("rsTitle").focus();
      return;
    }
    button.disabled = true;
    says.classList.remove("bad-inline");
    says.textContent = "Creating…";
    try {
      const me = await (await fetch("/rest/whoami", { headers: rsHeaders() })).json();
      if (!me || !me.authenticated || !me.name) throw new Error("you are not signed in");
      const form = new FormData();
      for (const [k, v] of Object.entries({ f: "json", type: "Scheduled Report", title, text: JSON.stringify({ parts: [] }) })) form.append(k, v);
      const response = await fetch(`/sharing/rest/content/users/${encodeURIComponent(me.name)}/addItem`, { method: "POST", headers: rsHeaders(), body: form });
      const made = await response.json().catch(() => null);
      if (!response.ok || !made || made.error || !made.id) throw new Error((made && made.error && made.error.message) || `${response.status}`);
      location.assign(`/studio/scheduled-report.html?id=${encodeURIComponent(made.id)}#contents`);
    } catch (e) {
      says.textContent = `The report was not created: ${String(e.message).replace(/\.+$/, "")}.`;
      says.classList.add("bad-inline");
      button.disabled = false;
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindReport, #rsBack, #rsCancel, #rsCreate") : null;
    if (!t) return;
    if (t.id === "kindReport") rsDraw();
    else if (t.id === "rsBack") { if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } } // eslint-disable-line no-undef
    else if (t.id === "rsCancel") $("addItem").close();
    else rsCreate(t);
  });
})();
