/*
  New item › Workflow — ADR-387 §5.6. Two steps, or an example that shows what can be done, kept as an item; then its design
  opens. Its own file, with prefixed names, because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const words = s => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(s) : s);

  function wsHeaders() {
    let token = null;
    try { token = sessionStorage.getItem("gis-token"); } catch { /* private mode */ }
    return { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) };
  }

  function wsDraw() {
    $("addItemTitle").textContent = "New workflow";
    $("addItemBody").innerHTML = `
      <div class="stacked"><label for="wsTitle">Title</label>
        <input type="text" id="wsTitle" maxlength="250" autocomplete="off" dir="auto"></div>
      <fieldset class="newkinds"><legend>Start from</legend>
        <label class="newkind"><input type="radio" name="wsFrom" value="blank" checked><span><b>Two steps</b><span class="hint">Something to do, and a question whether it is done well.</span></span></label>
        <label class="newkind"><input type="radio" name="wsFrom" value="inspection"><span><b>An inspection</b><span class="hint">A place is visited, what is found is written down, and what is broken is repaired.</span></span></label>
        <label class="newkind"><input type="radio" name="wsFrom" value="review"><span><b>A data review</b><span class="hint">Data is edited, checked in two ways at once, and accepted or edited again.</span></span></label>
      </fieldset>
      <p class="hint">Its steps, fields and people can all be changed. Whoever you share the item with sees its jobs.</p>`;
    $("addItemFoot").innerHTML = `
      <p class="hint footsays" id="wsSays" role="status" aria-live="polite"></p>
      <button type="button" class="ghost" id="wsBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="wsCancel">Cancel</button>
      <button type="button" class="primary" id="wsCreate">Create and open</button>`;
    $("wsTitle").focus();
    $("wsTitle").addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); if (!$("wsCreate").disabled) wsCreate($("wsCreate")); } });
    $("wsTitle").addEventListener("input", wsWell);
  }
  function wsWell() { $("wsTitleWhy")?.remove(); $("wsTitle").removeAttribute("aria-invalid"); $("wsTitle").removeAttribute("aria-describedby"); }

  async function wsCreate(button) {
    const title = $("wsTitle").value.trim(), says = $("wsSays"), from = (document.querySelector('input[name="wsFrom"]:checked') || {}).value || "blank";
    wsWell();
    if (!title) {
      const why = Object.assign(document.createElement("p"), { className: "bad-inline", id: "wsTitleWhy", textContent: "Give the workflow a title." });
      $("wsTitle").after(why);
      $("wsTitle").setAttribute("aria-invalid", "true");
      $("wsTitle").setAttribute("aria-describedby", why.id);
      $("wsTitle").focus();
      return;
    }
    button.disabled = true;
    says.classList.remove("bad-inline");
    says.textContent = "Creating…";
    try {
      const W = window.GraticulaWorkflow, me = await (await fetch("/rest/whoami", { headers: wsHeaders() })).json();
      if (!me || !me.authenticated || !me.name) throw new Error("you are not signed in");
      const form = new FormData();
      for (const [k, v] of Object.entries({ f: "json", type: "Workflow", title, text: JSON.stringify(W.written({ templates: [W.example(from, title.slice(0, 200), [], words)] })) })) form.append(k, v);
      const response = await fetch(`/sharing/rest/content/users/${encodeURIComponent(me.name)}/addItem`, { method: "POST", headers: wsHeaders(), body: form });
      const made = await response.json().catch(() => null);
      if (!response.ok || !made || made.error || !made.id) throw new Error((made && made.error && made.error.message) || `${response.status}`);
      location.assign(`/studio/workflow.html?id=${encodeURIComponent(made.id)}#design`);
    } catch (e) {
      says.textContent = `The workflow was not created: ${String(e.message).replace(/\.+$/, "")}.`;
      says.classList.add("bad-inline");
      button.disabled = false;
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindWorkflow, #wsBack, #wsCancel, #wsCreate") : null;
    if (!t) return;
    if (t.id === "kindWorkflow") wsDraw();
    else if (t.id === "wsBack") { if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } } // eslint-disable-line no-undef
    else if (t.id === "wsCancel") $("addItem").close();
    else wsCreate(t);
  });
})();
