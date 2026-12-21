/*
  New item › Experience — ADR-361 §5.9. A title, then a Web Experience item added through the portal's own `addItem`,
  unpublished as Portal's builder adds one (its data `{"__not_publish":true}`, web-experience-format.md §1), and the
  builder opens on it with a blank page; the builder's first Save writes the draft. Its own file, with prefixed names,
  because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);
  /** The keywords Portal's builder gives a new, unpublished experience (format §1), parsed so no reader takes them for words. */
  const XS_KEYWORDS = JSON.parse('["EXB Experience","JavaScript","Ready To Use","status: Draft","Web Application","Web Experience","Web Mapping Application","Web Page","Web Site"]');

  function xsToken() {
    try { return sessionStorage.getItem("gis-token"); } catch { return null; }
  }

  function xsDraw() {
    $("addItemTitle").textContent = "New experience";
    $("addItemBody").innerHTML = `
      <div class="stacked"><label for="xsTitle">Title</label>
        <input type="text" id="xsTitle" maxlength="250" autocomplete="off" aria-describedby="xsSays"></div>
      <p class="hint">An empty ArcGIS Experience Builder item opens in the builder, where you place text, pictures,
        buttons, a map and its legend, tables and charts on a page. ArcGIS Experience Builder can open the same item.</p>
      <p class="hint" id="xsSays" role="status" aria-live="polite"></p>`;
    $("addItemFoot").innerHTML = `
      <button type="button" class="ghost" id="xsBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="xsCancel">Cancel</button>
      <button type="button" class="primary" id="xsCreate">Create and build</button>`;
    $("xsTitle").focus();
    $("xsTitle").addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); $("xsCreate").click(); } });
    $("xsTitle").addEventListener("input", () => {
      $("xsTitle").removeAttribute("aria-invalid");
      $("xsSays").classList.remove("bad-inline");
      if ($("xsSays").classList.contains("bad-inline-title")) { $("xsSays").textContent = ""; $("xsSays").classList.remove("bad-inline-title"); }
    });
  }

  async function xsCreate(button) {
    const says = $("xsSays");
    const title = $("xsTitle").value.trim();
    if (!title) {
      says.textContent = "Give the experience a title.";
      says.classList.add("bad-inline", "bad-inline-title");
      $("xsTitle").setAttribute("aria-invalid", "true");
      $("xsTitle").focus();
      return;
    }
    button.disabled = true;
    says.classList.remove("bad-inline");
    says.textContent = "Creating…";
    try {
      const headers = { Accept: "application/json" };
      const token = xsToken();
      if (token) headers.Authorization = "Bearer " + token;
      const me = await (await fetch("/rest/whoami", { headers })).json();
      if (!me || !me.authenticated || !me.name) throw new Error("you are not signed in");
      const body = new URLSearchParams({
        f: "json", type: "Web Experience", title, typeKeywords: XS_KEYWORDS.join(","), text: JSON.stringify({ __not_publish: true }),
      });
      const response = await fetch(`/sharing/rest/content/users/${encodeURIComponent(me.name)}/addItem`, {
        method: "POST", headers: { ...headers, "Content-Type": "application/x-www-form-urlencoded" }, body,
      });
      const answer = await response.json().catch(() => null);
      if (!response.ok || !answer || answer.error || !answer.id) throw new Error((answer && answer.error && answer.error.message) || `${response.status}`);
      location.assign(`/studio/experience.html?id=${encodeURIComponent(answer.id)}&draft=true#mode=edit`);
    } catch (e) {
      says.textContent = `The experience was not created: ${String(e.message).replace(/\.+$/, "")}. Try again, or check that you are still signed in.`;
      says.classList.add("bad-inline");
      button.disabled = false;
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindExperience, #xsBack, #xsCancel, #xsCreate") : null;
    if (!t) return;
    if (t.id === "kindExperience") xsDraw();
    else if (t.id === "xsBack") {
      if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } // eslint-disable-line no-undef
    } else if (t.id === "xsCancel") $("addItem").close();
    else if (t.id === "xsCreate") xsCreate(t);
  });
})();
