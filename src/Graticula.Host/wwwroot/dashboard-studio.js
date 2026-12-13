/*
  New item › Dashboard — ADR-320 §5.1. A title, then an empty dashboard in the current family's shape
  (dashboard-core.js `blankDashboard`) is added through the portal's own `addItem`, as ArcGIS's designer adds one, and
  the designer opens on it. Its own file, with prefixed names, because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);

  function dsToken() {
    try { return sessionStorage.getItem("gis-token"); } catch { return null; }
  }

  function dsDraw() {
    $("addItemTitle").textContent = "New dashboard";
    $("addItemBody").innerHTML = `
      <div class="stacked"><label for="dsTitle">Title</label>
        <input type="text" id="dsTitle" maxlength="250" autocomplete="off" aria-describedby="dsSays"></div>
      <p class="hint">An empty ArcGIS Dashboards item opens in the designer, where you add indicators, charts, lists, a
        map and selectors. ArcGIS Dashboards can open the same item.</p>
      <p class="hint" id="dsSays" role="status" aria-live="polite"></p>`;
    $("addItemFoot").innerHTML = `
      <button type="button" class="ghost" id="dsBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="dsCancel">Cancel</button>
      <button type="button" class="primary" id="dsCreate">Create and design</button>`;
    $("dsTitle").focus();
    // A title being typed clears the refusal (UX review D12).
    $("dsTitle").addEventListener("input", () => {
      $("dsTitle").removeAttribute("aria-invalid");
      $("dsSays").classList.remove("bad-inline");
      if ($("dsSays").classList.contains("bad-inline-title")) { $("dsSays").textContent = ""; $("dsSays").classList.remove("bad-inline-title"); }
    });
  }

  async function dsCreate(button) {
    const says = $("dsSays");
    const title = $("dsTitle").value.trim();
    if (!title) {
      says.textContent = "Give the dashboard a title.";
      says.classList.add("bad-inline", "bad-inline-title");
      $("dsTitle").setAttribute("aria-invalid", "true");
      $("dsTitle").focus();
      return;
    }
    button.disabled = true;
    says.classList.remove("bad-inline");
    says.textContent = "Creating…";
    try {
      const headers = { Accept: "application/json" };
      const token = dsToken();
      if (token) headers.Authorization = "Bearer " + token;
      const me = await (await fetch("/rest/whoami", { headers })).json();
      if (!me || !me.authenticated || !me.name) throw new Error("you are not signed in");
      const body = new URLSearchParams({
        f: "json", type: "Dashboard", title,
        typeKeywords: "Dashboard,Operations Dashboard,ArcGIS Dashboards",
        text: JSON.stringify(window.GraticulaDashboard.blankDashboard(title)),
      });
      const response = await fetch(`/sharing/rest/content/users/${encodeURIComponent(me.name)}/addItem`, {
        method: "POST", headers: { ...headers, "Content-Type": "application/x-www-form-urlencoded" }, body,
      });
      const answer = await response.json().catch(() => null);
      if (!response.ok || !answer || answer.error || !answer.id) throw new Error((answer && answer.error && answer.error.message) || `${response.status}`);
      location.assign(`/studio/dashboard.html?id=${encodeURIComponent(answer.id)}#mode=edit`);
    } catch (e) {
      says.textContent = `The dashboard was not created: ${String(e.message).replace(/\.+$/, "")}. Try again, or check that you are still signed in.`;
      says.classList.add("bad-inline");
      button.disabled = false;
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindDashboard, #dsBack, #dsCancel, #dsCreate") : null;
    if (!t) return;
    if (t.id === "kindDashboard") dsDraw();
    else if (t.id === "dsBack") {
      // The New item dialog's first screen, which console.js draws.
      if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } // eslint-disable-line no-undef
    } else if (t.id === "dsCancel") $("addItem").close();
    else if (t.id === "dsCreate") dsCreate(t);
  });
})();
