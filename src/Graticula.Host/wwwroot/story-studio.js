/*
  New item › Story — ADR-384 §5.7. A title and which of the three it is — a story, a briefing of slides, a collection —
  then an empty document of that kind, kept as the item's draft as ArcGIS StoryMaps keeps one, and the builder opens on
  it. Its own file, with prefixed names, because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const S = window.GraticulaStory;
  const KINDS = [["story", "Story", "One page read from top to bottom: words, pictures, maps, charts."],
    ["briefing", "Briefing", "Slides shown one at a time, for a meeting."],
    ["collection", "Collection", "Stories, apps, maps and files put together under one cover."]];

  function ssHeaders() {
    let token = null;
    try { token = sessionStorage.getItem("gis-token"); } catch { /* private mode */ }
    return { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) };
  }

  async function ssPost(path, body) {
    const response = await fetch(`/sharing/rest/content/users/${path}`, { method: "POST", headers: ssHeaders(), body });
    const answer = await response.json().catch(() => null);
    if (!response.ok || !answer || answer.error || answer.success === false) throw new Error((answer && answer.error && answer.error.message) || `${response.status}`);
    return answer;
  }

  function ssDraw() {
    $("addItemTitle").textContent = "New story";
    $("addItemBody").innerHTML = `
      <div class="stacked"><label for="ssTitle">Title</label>
        <input type="text" id="ssTitle" maxlength="250" autocomplete="off" aria-describedby="ssSays"></div>
      <fieldset class="newkinds"><legend>What it is</legend>
        ${KINDS.map(([k, name, says], i) => `<label class="newkind"><input type="radio" name="ssKind" value="${k}"${i ? "" : " checked"}><span><b>${name}</b><span class="hint">${says}</span></span></label>`).join("")}
      </fieldset>
      <p class="hint">It opens empty in the builder, and nobody else sees it until you publish it.</p>`;
    $("addItemFoot").innerHTML = `
      <p class="hint footsays" id="ssSays" role="status" aria-live="polite"></p>
      <button type="button" class="ghost" id="ssBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="ssCancel">Cancel</button>
      <button type="button" class="primary" id="ssCreate">Create and write</button>`;
    $("ssTitle").focus();
    $("ssTitle").addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); if (!$("ssCreate").disabled) ssCreate($("ssCreate")); } });
    $("ssTitle").addEventListener("input", () => {
      if (!$("ssTitle").hasAttribute("aria-invalid")) return;
      $("ssTitle").removeAttribute("aria-invalid");
      $("ssTitle").setAttribute("aria-describedby", "ssSays");
      $("ssWhy")?.remove();
    });
  }

  async function ssCreate(button) {
    const says = $("ssSays"), title = $("ssTitle").value.trim();
    const kind = (document.querySelector('input[name="ssKind"]:checked') || {}).value || "story";
    if (!title) {
      // Beside the field, which takes the focus: the foot of a low window's dialog is out of sight from there.
      $("ssWhy")?.remove();
      $("ssTitle").insertAdjacentHTML("afterend", '<p class="bad-inline" id="ssWhy">Give the story a title.</p>');
      $("ssTitle").setAttribute("aria-describedby", "ssWhy");
      $("ssTitle").setAttribute("aria-invalid", "true");
      $("ssTitle").focus();
      return;
    }
    button.disabled = true;
    says.classList.remove("bad-inline");
    says.textContent = "Creating…";
    try {
      const me = await (await fetch("/rest/whoami", { headers: ssHeaders() })).json();
      if (!me || !me.authenticated || !me.name) throw new Error("you are not signed in");
      const user = encodeURIComponent(me.name), draft = `draft_${Date.now()}.json`;
      const made = await ssPost(`${user}/addItem`, new URLSearchParams({ f: "json", type: "StoryMap", title,
        typeKeywords: S.keywords([], { kind, draft }).join(","), text: "{}" }));
      if (!made.id) throw new Error("no item was made");
      const file = new FormData();
      file.append("f", "json");
      file.append("fileName", draft);
      file.append("file", new Blob([JSON.stringify(S.blank(kind, title))], { type: "application/json" }), draft);
      // The builder starts an empty document of the item's kind by itself, so a draft that could not be kept costs nothing.
      await ssPost(`${user}/items/${encodeURIComponent(made.id)}/addResources`, file).catch(() => {});
      location.assign(`/studio/story.html?id=${encodeURIComponent(made.id)}#mode=edit`);
    } catch (e) {
      says.textContent = `The story was not created: ${String(e.message).replace(/\.+$/, "")}. Try again, or check that you are still signed in.`;
      says.classList.add("bad-inline");
      button.disabled = false;
    }
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindStory, #ssBack, #ssCancel, #ssCreate") : null;
    if (!t) return;
    if (t.id === "kindStory") ssDraw();
    else if (t.id === "ssBack") { if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } } // eslint-disable-line no-undef
    else if (t.id === "ssCancel") $("addItem").close();
    else ssCreate(t);
  });
})();
