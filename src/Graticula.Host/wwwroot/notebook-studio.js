/*
  New item › Notebook — ADR-385 §5.7. An empty notebook, or a Jupyter file from this computer, kept as an item; then the
  notebook opens. Its own file, with prefixed names, because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);

  function nsHeaders() {
    let token = null;
    try { token = sessionStorage.getItem("gis-token"); } catch { /* private mode */ }
    return { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) };
  }

  function nsDraw() {
    $("addItemTitle").textContent = "New notebook";
    $("addItemBody").innerHTML = `
      <fieldset class="newkinds"><legend>Start from</legend>
        <label class="newkind"><input type="radio" name="nsFrom" value="blank" checked><span><b>An empty notebook</b><span class="hint">One cell for words and one for code.</span></span></label>
        <label class="newkind"><input type="radio" name="nsFrom" value="file"><span><b>A Jupyter file</b><span class="hint">A notebook you have as an .ipynb file, with what its cells answered.</span></span></label>
      </fieldset>
      <div class="stacked" id="nsFileRow" hidden><label for="nsFile">Notebook file (.ipynb)</label>
        <input type="file" id="nsFile" accept=".ipynb,application/x-ipynb+json"></div>
      <div class="stacked"><label for="nsTitle">Title</label>
        <input type="text" id="nsTitle" maxlength="250" autocomplete="off" dir="auto"></div>
      <p class="hint">Python runs on the server as you: a notebook reads and changes what you may, and nothing else.</p>`;
    $("addItemFoot").innerHTML = `
      <p class="hint footsays" id="nsSays" role="status" aria-live="polite"></p>
      <button type="button" class="ghost" id="nsBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="nsCancel">Cancel</button>
      <button type="button" class="primary" id="nsCreate">Create and open</button>`;
    $("nsTitle").focus();
    $("nsTitle").addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); if (!$("nsCreate").disabled) nsCreate($("nsCreate")); } });
    $("nsTitle").addEventListener("input", () => nsWell($("nsTitle")));
    $("nsFile").addEventListener("change", () => {
      nsWell($("nsFile"));
      const file = $("nsFile").files[0];
      // A title nobody typed follows the file, and one somebody typed stays.
      if (file && (!$("nsTitle").value.trim() || $("nsTitle").value === $("nsFile").dataset.gave)) {
        $("nsTitle").value = $("nsFile").dataset.gave = file.name.replace(/\.(ipynb|json)$/i, "");
        nsWell($("nsTitle"));
      }
    });
    for (const r of document.querySelectorAll('input[name="nsFrom"]')) r.addEventListener("change", () => { $("nsFileRow").hidden = nsFrom() !== "file"; });
  }
  const nsFrom = () => (document.querySelector('input[name="nsFrom"]:checked') || {}).value || "blank";

  /** What is wrong with a field stands beside it and takes the focus: a low window's dialog foot is out of sight. */
  function nsWrong(input, words) {
    nsWell(input);
    const why = document.createElement("p");
    why.className = "bad-inline";
    why.id = `${input.id}Why`;
    why.textContent = words;
    input.after(why);
    input.setAttribute("aria-describedby", why.id);
    input.setAttribute("aria-invalid", "true");
    input.focus();
  }
  function nsWell(input) {
    $(`${input.id}Why`)?.remove();
    input.removeAttribute("aria-invalid");
    input.removeAttribute("aria-describedby");
  }

  const nsBlank = title => JSON.stringify({ cells: [{ cell_type: "markdown", id: "words", metadata: {}, source: `# ${title}` },
    { cell_type: "code", id: "code", metadata: {}, source: "import graticula", outputs: [], execution_count: null }],
  metadata: { kernelspec: { name: "python3", display_name: "Python 3", language: "python" }, language_info: { name: "python" } }, nbformat: 4, nbformat_minor: 5 });

  async function nsCreate(button) {
    const says = $("nsSays"), title = $("nsTitle").value.trim();
    let text = null;
    if (nsFrom() === "file") {
      const file = $("nsFile").files[0];
      if (!file) return nsWrong($("nsFile"), "Choose the notebook's file.");
      text = await file.text();
      let read = null;
      try { read = JSON.parse(text); } catch { /* said below */ }
      if (!read || !Array.isArray(read.cells) && !Array.isArray(read.worksheets)) return nsWrong($("nsFile"), "This file is not a Jupyter notebook.");
      if (!(read.nbformat >= 4)) return nsWrong($("nsFile"), "This notebook is of a format before 4. Open and save it in Jupyter, which brings it up to date.");
    }
    if (!title) return nsWrong($("nsTitle"), "Give the notebook a title.");
    button.disabled = true;
    says.classList.remove("bad-inline");
    says.textContent = "Creating…";
    try {
      const me = await (await fetch("/rest/whoami", { headers: nsHeaders() })).json();
      if (!me || !me.authenticated || !me.name) throw new Error("you are not signed in");
      const form = new FormData();
      for (const [k, v] of Object.entries({ f: "json", type: "Notebook", title, typeKeywords: "Notebook, Python" })) form.append(k, v);
      form.append("file", new Blob([text ?? nsBlank(title)], { type: "application/x-ipynb+json" }), "notebook.ipynb");
      const response = await fetch(`/sharing/rest/content/users/${encodeURIComponent(me.name)}/addItem`, { method: "POST", headers: nsHeaders(), body: form });
      const made = await response.json().catch(() => null);
      if (!response.ok || !made || made.error || !made.id) throw new Error((made && made.error && made.error.message) || `${response.status}`);
      location.assign(`/studio/notebook.html?id=${encodeURIComponent(made.id)}`);
    } catch (e) {
      says.textContent = `The notebook was not created: ${String(e.message).replace(/\.+$/, "")}.`;
      says.classList.add("bad-inline");
      button.disabled = false;
    }
    return undefined;
  }

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindNotebook, #nsBack, #nsCancel, #nsCreate") : null;
    if (!t) return;
    if (t.id === "kindNotebook") nsDraw();
    else if (t.id === "nsBack") { if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } } // eslint-disable-line no-undef
    else if (t.id === "nsCancel") $("addItem").close();
    else nsCreate(t);
  });
})();
