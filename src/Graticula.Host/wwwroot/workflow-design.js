/*
  The design of a workflow — ADR-387 §5.6: its templates, with their fields, steps and the ways between them, written over
  workflow-core.js and saved as the item's own JSON. The drawing is made from the steps; everything is done from the lists and
  the panel beside it, so that nothing needs a pointer.
*/
(function () {
  "use strict";

  const W = window.GraticulaWorkflow, P = window.GraticulaWorkflowPage;
  const { $, el, add, tl, say, heard, api, dialog, closes, wrong, field, check, select, picker, KIND, PRIORITY } = P;
  const d = { doc: null, saved: "", template: null, step: null, undo: [], redo: [], mark: "", at: 0, modified: 0, saving: false, box: null, wants: null, needed: new Map() };
  const list = v => (Array.isArray(v) ? v : []);
  const now = () => d.doc.templates.find(t => t.id === d.template) || d.doc.templates[0] || null;
  const text = () => JSON.stringify(W.written(d.doc));
  const dirty = () => !!d.doc && text() !== d.saved;

  const WHY = {
    "no-name": "The template has no name.", "no-steps": "The template has no steps.", "no-label": "A field has no name.", "no-options": "A choice has nothing to choose from.", "step-no-name": "It has no name.",
    unreached: "Nothing leads to it.", "no-target": "It leads to a step there is not.", "no-answers": "The question has no answers.", "answer-no-words": "An answer has no words.", "no-ways": "It has no way on.",
    "two-otherwise": "Only one way may have no condition.", "no-url": "It has no address.", "no-tool": "No tool is chosen.", "no-notebook": "No notebook is chosen.", "no-template": "No template is chosen.",
    nobody: "Nobody is chosen to do it.", "no-otherwise": "No way is taken when no condition fits: add one with no condition.", "no-value": "A condition has no value to compare with.",
    "no-task": "No task of the tool is chosen.", "no-parameter": "A value the tool needs is not given.", "bad-days": "The days until it is due are a whole number up to 3650, or nothing.", endless: "It comes back to itself with no person's step on the way, which would never end.",
  };
  const KINDS_SAY = {
    manual: "Somebody does something and says that it is done.", question: "Somebody chooses an answer, and the answer says where the job goes.", open: "Somebody opens an address, such as a map or a form, and says that it is done.",
    location: "Somebody sets the job's place.", decide: "The server goes the first way whose condition fits the job.", set: "The server writes values into the job.", webhook: "The server calls an address of another system and may keep what it answers.",
    tool: "The server runs an analysis tool and may keep what it answers.", notebook: "The server runs a notebook from beginning to end.", job: "The server creates another job, and waits for it if you say so.",
  };

  /** The values a tool needs and has none of its own for, once its service has said so. */
  const key = s => `${s.settings.service}|${s.settings.task}`;
  const given = v => v !== undefined && v !== null && String(typeof v === "string" ? v : JSON.stringify(v)).trim() !== "";
  const lacks = s => list(d.needed.get(key(s))).filter(n => !given((s.settings.parameters || {})[n]));
  const problems = t => W.problems(t, d.doc.templates, lacks);

  /** A template as it was read, with everything the page counts on. */
  function whole(t) {
    t.fields = list(t.fields); t.steps = list(t.steps); t.paths = list(t.paths); t.assign ||= { to: "anyone" }; t.priority ||= "medium"; t.description ||= "";
    for (const f of t.fields) { f.options = list(f.options); f.type ||= "text"; }
    for (const s of t.steps) { s.assign ||= { to: "anyone" }; s.settings ||= {}; s.needs = list(s.needs); }
    for (const p of t.paths) p.to ||= "";
    t.start ||= t.steps[0]?.id || "";
    return t;
  }
  function load(workflow) {
    d.doc = W.copy(workflow || {});
    d.doc.templates = list(d.doc.templates).map(whole);
    d.doc.managers = list(d.doc.managers); d.doc.creators = list(d.doc.creators);
    d.saved = text();
    d.undo = []; d.redo = []; d.mark = "";
  }

  // ------------------------------------------------------------------------------------------------- a change

  /** What is about to change is kept, so that it can be taken back; letters written one after another are one change. */
  function change(act, { mark = "", draw = true, focus = null } = {}) {
    if (!mark || mark !== d.mark || Date.now() - d.at > 4000) { d.undo.push({ doc: JSON.stringify(d.doc), template: d.template, step: d.step }); if (d.undo.length > 100) d.undo.shift(); }
    d.mark = mark; d.at = Date.now(); d.redo = [];
    if (d.refused) { d.refused = false; say(""); }
    act();
    if (draw) redraw(focus); else aside();
  }
  function back(from, to, words) {
    const was = from.pop();
    if (!was) return;
    to.push({ doc: JSON.stringify(d.doc), template: d.template, step: d.step });
    d.doc = JSON.parse(was.doc); d.template = was.template; d.step = was.step; d.mark = "";
    redraw();
    heard(tl(words));
  }

  // ------------------------------------------------------------------------------------------------- the pieces

  /** Text with values of the job in it: the field, and a list that puts one where the caret is. */
  function filled(id, label, value, changed, { long = false, hint = null, ltr = false } = {}) {
    const t = now(), input = el(long ? "textarea" : "input", { ...(long ? { rows: 4 } : { type: "text" }), maxlength: long ? 4000 : 2000, autocomplete: "off", spellcheck: long ? null : "false", dir: ltr ? "ltr" : "auto", value: value ?? "", oninput: () => changed(input.value) });
    const values = [["", tl("Insert a value of the job…"), true], ["job.number", tl("Number"), true], ["job.title", tl("Title"), true], ["job.priority", tl("Priority"), true], ["job.creator", tl("Who created it"), true], ["job.owner", tl("Who has it"), true], ["job.due", tl("Due day"), true],
      ...t.fields.map(f => [`field.${f.name}`, f.label, true]), ...t.steps.filter(s => s.kind === "question").map(s => [`answer.${s.id}`, tl("answer to {0}", s.name), true]), ["location.x", tl("Longitude"), true], ["location.y", tl("Latitude"), true]];
    const put = select(values, "", v => { if (!v) return; const at = input.selectionStart ?? input.value.length; input.setRangeText(`{{${v}}}`, at, input.selectionEnd ?? at, "end"); put.value = ""; changed(input.value); input.focus(); });
    put.id = `${id}Put`;
    put.setAttribute("aria-label", tl("Insert a value of the job into {0}", tl(label)));
    const box = field(id, label, input, hint);
    box.append(put);
    return box;
  }

  /** Names with values: `keys` are what can be named, or null when any name can be written. */
  function rows(id, label, object, changed, { keys = null, nameLabel = "Name", valueLabel = "Value", hint = null, plain = false, addLabel = "Add a value" } = {}) {
    let all = Object.entries(object || {}).map(([k, v]) => [k, typeof v === "string" ? v : JSON.stringify(v)]);
    const box = el("fieldset.wfRows", { id }, el("legend", {}, label), hint ? el("p.wfHint", {}, hint) : null), body = el("div");
    const value = v => { if (/^\s*[[{]/.test(v)) try { return JSON.parse(v); } catch { /* words that begin so */ } return v; };
    const told = () => changed(Object.fromEntries(all.filter(([k]) => k).map(([k, v]) => [k, plain ? v : value(v)])));
    const draw = () => body.replaceChildren(...all.map(([k, v], i) => {
      const name = keys ? select([["", tl("Choose…"), true], ...keys(), ...(k && !keys().some(x => x[0] === k) ? [[k, k, true]] : [])], k, x => { all[i][0] = x; told(); }) : el("input", { type: "text", maxlength: 200, autocomplete: "off", spellcheck: "false", dir: "ltr", value: k, oninput: () => { all[i][0] = name.value.trim(); told(); } });
      name.id = `${id}N${i}`;
      name.setAttribute("aria-label", tl("{0} {1}", tl(nameLabel), i + 1));
      const entry = plain && valueLabel === "Path" ? el("div.wfField", {}, el("input", { type: "text", id: `${id}V${i}`, autocomplete: "off", spellcheck: "false", dir: "ltr", "aria-label": tl("{0} {1}", tl(valueLabel), i + 1), value: v, oninput: e => { all[i][1] = e.target.value.trim(); told(); } })) : filled(`${id}V${i}`, valueLabel, v, x => { all[i][1] = x; told(); });
      return el("div.wfPairRow", {}, name, entry, el("button", { type: "button", "aria-label": tl("Remove {0}", k || tl("{0} {1}", tl(nameLabel), i + 1)), onclick: () => { all.splice(i, 1); told(); draw(); $(`${id}Add`).focus(); } }, "×"));
    }));
    draw();
    return add(box, body, el("button", { type: "button", id: `${id}Add`, onclick: () => { all.push(["", ""]); draw(); $(`${id}N${all.length - 1}`).focus(); } }, addLabel));
  }

  const properties = (setting = false) => { const t = now(); return [["job.priority", tl("Priority"), true], ["job.title", tl("Title"), true], ["job.owner", tl("Who has the job"), true], ...(setting ? [["job.due", tl("Due day"), true]] : []), ...t.fields.map(f => [`field.${f.name}`, f.label, true]), ...(setting ? [] : t.steps.filter(s => s.kind === "question").map(s => [`answer.${s.id}`, tl("answer to {0}", s.name), true]))]; };
  const fieldKeys = () => now().fields.map(f => [f.name, f.label, true]);

  /** Where a way leads: a step, the end, or a new step. */
  function target(id, value, changed, { ends = true, label } = {}) {
    const t = now(), s = select([...(ends ? [["", tl("The job ends"), true]] : [["-", tl("Choose…"), true]]), ...t.steps.map(x => [x.id, x.name || x.id, true]), ["+", tl("A new step…"), true]], value, v => changed(v));
    s.id = id;
    s.setAttribute("aria-label", label);
    return s;
  }
  function lead(path, to) {
    const t = now();
    if (to !== "+") { change(() => { path.to = to; }); return; }
    change(() => { const made = W.step(W.idOf("step", t.steps.map(s => s.id), "step"), tl("New step")); t.steps.push(made); path.to = made.id; d.step = made.id; }, { focus: "wfStepName" });
  }

  function ways(s) {
    const t = now(), on = W.after(t, s.id), box = el("fieldset.wfRows", { id: "wfWays" }, el("legend", {}, s.kind === "question" ? "Answers" : "Then"));
    if (s.kind === "decide") add(box, el("p.wfHint", {}, "The first way whose condition fits is taken, and the way with no condition when none does."));
    on.forEach((p, i) => {
      const row = el("div.wfWayRow"), n = i + 1, drop = el("button", { type: "button", id: `wfWayDrop${i}`, "aria-label": tl("Remove way {0}", n), onclick: () => change(() => { t.paths.splice(t.paths.indexOf(p), 1); }, { focus: "wfAddWay" }) }, "×");
      const move = i && s.kind !== "manual" ? el("button", { type: "button", id: `wfWayUp${i}`, "aria-label": tl("Move way {0} up", n), onclick: () => change(() => { const a = t.paths.indexOf(p), b = t.paths.indexOf(on[i - 1]); [t.paths[a], t.paths[b]] = [t.paths[b], t.paths[a]]; }, { focus: i > 1 ? `wfWayUp${i - 1}` : `wfWayTo0` }) }, "↑") : null;
      if (s.kind === "question") add(row, el("input", { type: "text", id: `wfAnswer${i}`, maxlength: 200, autocomplete: "off", dir: "auto", "aria-label": tl("Answer {0}", n), placeholder: tl("Answer"), value: p.label || "", oninput: e => change(() => { p.label = e.target.value; }, { mark: `answer${i}`, draw: false }) }));
      if (s.kind === "decide") add(row, condition(p, i));
      add(row, el("span.wfTo", {}, el("span", { "aria-hidden": "true" }, "→"), target(`wfWayTo${i}`, p.to, v => lead(p, v), { label: s.kind === "question" ? tl("Where answer {0} leads", n) : tl("Where way {0} leads", n), ends: true }), ["question", "decide"].includes(s.kind) ? move : null, drop));
      box.append(row);
    });
    if (!on.length) add(box, el("p.wfHint", {}, s.kind === "question" ? "The question has no answers." : s.kind === "decide" ? "It has no way on." : "The job ends here, unless other steps are still to be done."));
    add(box, el("button", { type: "button", id: "wfAddWay", onclick: () => change(() => { t.paths.push({ from: s.id, to: s.kind === "question" || s.kind === "decide" ? "" : t.steps.find(x => x.id !== s.id && !on.some(p => p.to === x.id))?.id || "", ...(s.kind === "question" ? { label: "" } : s.kind === "decide" && !on.every(p => p.when) ? { when: { property: "job.priority", is: "=", value: "high" } } : {}) }); }, { focus: s.kind === "question" ? `wfAnswer${on.length}` : s.kind === "decide" ? `wfIf${on.length}` : `wfWayTo${on.length}` }) },
      s.kind === "question" ? "Add an answer" : s.kind === "decide" ? "Add a way" : on.length ? "Go on to another step at the same time" : "Go on to a step"));
    return box;
  }
  function condition(p, i) {
    const t = now(), w = p.when, box = el("div.wfWhen");
    const what = select([["", tl("Otherwise"), true], ...properties()], w ? w.property : "", v => change(() => { if (!v) delete p.when; else p.when = { property: v, is: "=", value: v === "job.priority" ? "high" : "" }; }));
    what.id = `wfIf${i}`;
    what.setAttribute("aria-label", tl("Condition of way {0}", i + 1));
    box.append(what);
    if (!w) return box;
    const f = w.property.startsWith("field.") ? t.fields.find(x => `field.${x.name}` === w.property) : null;
    const words = { "=": "is equal to", "!=": "is not", "<": "less than", "<=": "at most", ">": "more than", ">=": "at least", contains: "contains the text", empty: "is empty", filled: "is filled in" };
    const is = select(W.COMPARISONS.map(c => [c, tl(words[c]), true]), w.is, v => change(() => { w.is = v; if (["empty", "filled"].includes(v)) w.value = ""; }));
    is.id = `wfIs${i}`;
    is.setAttribute("aria-label", tl("Comparison of way {0}", i + 1));
    box.append(is);
    if (["empty", "filled"].includes(w.is)) return box;
    const asked = w.property.startsWith("answer.") ? W.after(t, w.property.slice(7)).map(x => x.label).filter(Boolean).map(x => [x, x, true]) : null;
    const options = w.property === "job.priority" ? W.PRIORITIES.map(x => [x, tl(PRIORITY[x]), true]) : f && f.type === "choice" ? f.options.filter(Boolean).map(x => [x, x, true]) : f && f.type === "yesno" ? [["yes", tl("Yes"), true], ["no", tl("No"), true]] : asked;
    const keep = v => change(() => { w.value = v; }, { mark: `value${i}`, draw: false });
    const value = options && ["=", "!="].includes(w.is) || w.property === "job.priority" ? select([...(options.some(o => o[0] === w.value) ? [] : [[w.value, w.value || tl("Choose…"), true]]), ...options], w.value, keep)
      : el("input", { type: f && f.type === "date" ? "date" : "text", inputmode: f && f.type === "number" ? "decimal" : null, autocomplete: "off", dir: "auto", value: w.value, oninput: e => keep(e.target.value) });
    value.id = `wfValue${i}`;
    value.setAttribute("aria-label", tl("Value of way {0}", i + 1));
    box.append(value);
    return box;
  }

  // ------------------------------------------------------------------------------------------------- what the server does

  /** The geoprocessing services there are: the server's own analysis tools, which its directory does not list, and what is published. */
  let tools = null;
  async function toolsHere() {
    const root = await api("/rest/services?f=json"), all = (await Promise.all([root, ...list(root.folders).map(f => api(`/rest/services/${encodeURIComponent(f)}?f=json`).catch(() => ({})))])).flatMap(d => list(d.services)).filter(s => s.type === "GPServer").map(s => s.name);
    const own = (await Promise.all(["System/SpatialAnalysisTools", "System/RasterAnalysisTools"].map(n => described(`/rest/services/${n}/GPServer`).then(() => n, () => null)))).filter(Boolean);
    // What is looked for is a task, such as Create Buffers, and not the service that has it.
    const names = [...own, ...all.filter(n => !own.includes(n))], spaced = n => n.replace(/_/g, " ").replace(/([a-z])([A-Z])/g, "$1 $2");
    return (await Promise.all(names.map(async name => list((await described(at(name)).catch(() => ({}))).tasks).map(task => ({ name, task, title: spaced(task), owner: spaced(name.split("/").pop()) }))))).flat();
  }

  /** What the reader may use, found by its words: answers with the one that is taken. */
  function finder(title, search, take) {
    const words = el("input", { type: "search", autocomplete: "off", dir: "auto" }), found = el("ul.wfFound");
    const box = dialog(title, [field("wfFind", "Search", words), found], [closes()]);
    let asked = 0, wait = 0;
    const look = async () => {
      const mine = ++asked, q = words.value.trim().replace(/["():]/g, " ");
      box.says(tl("Searching…"));
      try {
        const all = await search(q);
        if (mine !== asked) return;
        found.replaceChildren(...all.map(r => el("li", {}, el("button", { type: "button", onclick: () => { box.close(); take(r); } }, el("strong", { translate: "no", dir: "auto" }, r.title), " ", el("span.wfHint", { translate: "no" }, r.owner)))));
        box.says(all.length ? "" : tl("Nothing was found."));
      } catch (e) { if (mine === asked) box.says(P.reason(e), true); }
    };
    words.addEventListener("input", () => { clearTimeout(wait); wait = setTimeout(look, 300); });
    words.focus();
    look();
  }
  const notebooks = async q => list((await api("/sharing/rest/search", { form: { q: `${q ? `(${q}) AND ` : ""}type:"Notebook"`, num: "30", sortField: "modified", sortOrder: "desc" } })).results);
  const toolNames = async q => (await (tools ||= toolsHere().catch(e => { tools = null; throw e; }))).filter(t => q.toLowerCase().split(/\s+/).every(w => `${t.title} ${t.task} ${t.owner} ${t.name}`.toLowerCase().includes(w)));
  const about = new Map();
  /** What a service or a task says of itself, asked once. */
  const described = url => { if (!about.has(url)) about.set(url, api(`${url}?f=json`).catch(e => { about.delete(url); throw e; })); return about.get(url); };
  const at = name => `/rest/services/${name.split("/").map(encodeURIComponent).join("/")}/GPServer`, service = s => at(s.settings.service);
  /** A task with what it takes, and what of it has to be given kept for `lacks`. */
  async function taskOf(s) {
    const of = await described(`${service(s)}/${encodeURIComponent(s.settings.task)}`), takes = list(of.parameters).filter(p => p.direction !== "esriGPParameterDirectionOutput");
    d.needed.set(key(s), takes.filter(p => p.parameterType === "esriGPParameterTypeRequired" && !given(p.defaultValue)).map(p => p.name));
    return { of, takes };
  }
  /** What the tools of the whole design need, asked once it is open. */
  async function learn() {
    await Promise.all(d.doc.templates.flatMap(t => t.steps).filter(s => s.kind === "tool" && s.settings.service && s.settings.task && !d.needed.has(key(s))).map(s => taskOf(s).catch(() => null)));
    if (d.box && d.box.isConnected && now()) aside();
  }
  /** A task chosen: a row for everything it cannot do without. */
  async function chooseTask(x, name, task, focus) {
    const s = { settings: { service: name, task } };
    if (task) await taskOf(s).catch(() => null);
    d.wants = focus;
    change(() => { x.service = name; if (task) x.task = task; else delete x.task; delete x.into; const needs = list(d.needed.get(key(s))); if (needs.length) x.parameters = Object.fromEntries(needs.map(n => [n, ""])); else delete x.parameters; }, { focus });
  }

  function settings(s) {
    const x = s.settings, t = now(), keep = (key, mark) => v => change(() => { if (v === "" || v === undefined) delete x[key]; else x[key] = v; }, { mark: mark || key, draw: false });
    if (s.kind === "open") return [filled("wfUrl", "Address", x.url, keep("url"), { ltr: true, hint: "It opens in a new tab. The name of the site is written out; values of the job may follow it." })];
    if (s.kind === "webhook") return [filled("wfUrl", "Address", x.url, keep("url"), { ltr: true, hint: "The server sends the job there as JSON. Everybody who may open this workflow can read the address." }),
      rows("wfBody", "Sent with it", x.body, keep("body"), { hint: "Left empty, what is sent is the job itself." }),
      t.fields.length ? rows("wfInto", "Kept from the answer", x.into, keep("into"), { keys: fieldKeys, nameLabel: "Field", valueLabel: "Path", plain: true, hint: "Where in the answer the value is, such as result.number.", addLabel: "Keep a value" }) : null];
    if (s.kind === "tool") return tool(s);
    if (s.kind === "notebook") return [el("p.wfChosen", {}, x.item ? el("a", { href: `/studio/notebook.html?id=${encodeURIComponent(x.item)}`, target: "_blank", id: "wfNotebookName", translate: "no", dir: "auto" }, x.item) : "No notebook is chosen.", " ",
      el("button", { type: "button", id: "wfPickNotebook", onclick: () => finder("Choose a notebook", notebooks, r => change(() => { x.item = r.id; }, { focus: "wfPickNotebook" })) }, "Choose a notebook…")),
    x.item ? rows("wfGiven", "Values it is given", x.parameters, keep("parameters"), { plain: true, hint: "The names its parameters cell gives values to." }) : null];
    if (s.kind === "set") return [rows("wfSet", "Values", x.values, keep("values"), { keys: () => properties(true), nameLabel: "What", plain: true })];
    if (s.kind === "job") {
      const other = d.doc.templates.find(o => o.id === x.template), into = select([["", tl("Choose a template"), true], ...d.doc.templates.map(o => [o.id, o.name, true])], x.template || "", v => change(() => { x.template = v; delete x.fields; }));
      return [field("wfOther", "Template of the new job", into), filled("wfOtherTitle", "Its title", x.title, keep("title"), { hint: "Left empty, it is the template's name." }),
        other && other.fields.length ? rows("wfOtherFields", "Its fields", x.fields, keep("fields"), { keys: () => other.fields.map(f => [f.name, f.label, true]), nameLabel: "Field", plain: true }) : null,
        check("wfOtherWait", "Go on only when the new job is done", x.wait === true, on => change(() => { if (on) x.wait = true; else delete x.wait; }, { draw: false })), check("wfOtherPlace", "Give it the place of this job", x.location !== false, on => change(() => { if (on) delete x.location; else x.location = false; }, { draw: false }))];
    }
    return [];
  }
  /** What was to have the focus and was not there yet. */
  function wanted() {
    const to = d.wants && $(d.wants);
    if (!to) return;
    d.wants = null;
    if ([document.body, $("wfStepHead"), null].includes(document.activeElement)) to.focus();
  }
  function tool(s) {
    const x = s.settings, t = now(), box = el("div", { id: "wfTool" }), more = el("div");
    const pick = el("button", { type: "button", id: "wfPickTool", onclick: () => finder("Choose an analysis tool", toolNames, r => chooseTask(x, r.name, r.task, "wfPickTool")) }, "Choose a tool…");
    add(box, el("p.wfChosen", {}, x.service ? el("bdi", { translate: "no" }, x.service) : "No tool is chosen.", " ", pick), more);
    if (!x.service) return [box];
    const keep = key => v => change(() => { x[key] = v; }, { mark: key, draw: false });
    described(service(s)).then(async got => {
      const tasks = list(got.tasks);
      if (!x.task && tasks.length === 1) { x.task = tasks[0]; aside(); }
      add(more, field("wfTask", "Task", select([["", tl("Choose a task"), true], ...tasks.map(n => [n, n, true])], x.task || "", v => chooseTask(x, x.service, v, "wfTask"))));
      wanted();
      if (!x.task) return;
      const { of } = await taskOf(s), all = list(of.parameters), named = p => [p.name, p.displayName && p.displayName !== p.name ? `${p.displayName} (${p.name})` : p.name, true];
      const takes = all.filter(p => p.direction !== "esriGPParameterDirectionOutput"), gives = all.filter(p => p.direction === "esriGPParameterDirectionOutput");
      const needs = takes.filter(p => list(d.needed.get(key(s))).includes(p.name)).map(p => p.displayName || p.name);
      aside();
      add(more, of.description ? el("p.wfHint", { translate: "no", dir: "auto" }, String(of.description).replace(/<[^>]*>/g, " ")) : null,
        needs.length ? el("p.wfHint", { translate: "no", dir: "auto" }, tl("It needs: {0}", needs.join(", "))) : null,
        takes.length ? rows("wfParams", "Values it is given", x.parameters, keep("parameters"), { keys: () => takes.map(named), nameLabel: "Parameter", plain: true }) : null,
        gives.length && t.fields.length ? rows("wfInto", "Kept from its answer", x.into, keep("into"), { keys: fieldKeys, nameLabel: "Field", valueLabel: "Path", plain: true, hint: tl("The name of what it gives, and where in it the value is: {0}", gives.map(p => `${p.name}.value`).join(", ")), addLabel: "Keep a value" }) : null);
      wanted();
    }).catch(e => add(more, el("p.bad", {}, P.reason(e))));
    return [box];
  }

  // ------------------------------------------------------------------------------------------------- the panels

  function stepPanel(s) {
    const t = now(), auto = W.AUTOMATIC.has(s.kind), box = el("section.wfPanel", { "aria-labelledby": "wfStepHead" });
    const name = el("input", { type: "text", maxlength: 200, autocomplete: "off", dir: "auto", value: s.name, oninput: () => change(() => { s.name = name.value; }, { mark: "name", draw: false }) });
    const kind = el("select", { onchange: () => change(() => {
      s.kind = kind.value; s.settings = {};
      const on = W.after(t, s.id);
      if (s.kind === "question") on.forEach((p, i) => { p.label ||= i ? tl("Answer {0}", i + 1) : tl("Yes"); }); 
      if (s.kind === "question" && !on.length) t.paths.push({ from: s.id, to: "", label: tl("Yes") }, { from: s.id, to: "", label: tl("No") });
      if (s.kind !== "question") for (const p of on) delete p.label;
      if (s.kind !== "decide") for (const p of on) delete p.when;
      // A rule to begin with, and where a job goes that fits none.
      if (s.kind === "decide") {
        if (!on.length) t.paths.push({ from: s.id, to: "" });
        t.paths.splice(t.paths.findIndex(p => p.from === s.id), 0, { from: s.id, to: on[0]?.to || "", when: { property: "job.priority", is: "=", value: "high" } });
      }
      if (!["question", "decide"].includes(s.kind)) t.paths = t.paths.filter(p => p.from !== s.id || p.to);
    }) }, [["Somebody does it", W.KINDS.filter(k => !W.AUTOMATIC.has(k))], ["The server does it", W.KINDS.filter(k => W.AUTOMATIC.has(k))]].map(([words, all]) => el("optgroup", { label: words }, all.map(k => el("option", { value: k }, KIND[k])))));
    kind.value = s.kind;
    const who = auto ? null : picker("wfWho", "Who does it", s.assign, { own: true, changed: v => change(() => { s.assign = v; }, { mark: "who", draw: false }) });
    const joins = t.paths.filter(p => p.to === s.id && p.from !== s.id).length > 1;
    add(box, el("h3", { id: "wfStepHead", tabindex: -1 }, "The step"), field("wfStepName", "Name", name), field("wfKind", "Kind", kind, KINDS_SAY[s.kind]),
      auto ? el("p.wfHint", {}, ["webhook", "tool", "notebook", "job"].includes(s.kind) ? "It is done with the rights of whoever saved the design last." : "The server does it at once.") : who.box,
      auto ? null : filled("wfInstructions", "What is to be done", s.instructions, v => change(() => { s.instructions = v; }, { mark: "instructions", draw: false }), { long: true }), settings(s),
      auto || !t.fields.length ? null : el("fieldset.wfRows", {}, el("legend", {}, "Fields to be filled in before it is done"), t.fields.map((f, i) => { const c = check(`wfNeeds${i}`, f.label, s.needs.includes(f.name), on => change(() => { s.needs = on ? [...s.needs, f.name] : s.needs.filter(n => n !== f.name); }, { draw: false })); c.querySelector("label").translate = false; return c; })),
      auto ? null : check("wfNeedsFile", "A file has to be added before it is done", s.needsFile, on => change(() => { if (on) s.needsFile = true; else delete s.needsFile; }, { draw: false })),
      joins || s.join ? check("wfJoin", "Wait until every way that leads here has come", s.join, on => change(() => { if (on) s.join = true; else delete s.join; }, { draw: false })) : null, ways(s),
      el("p.wfRow", {}, el("button", { type: "button", id: "wfAfter", onclick: () => change(() => { d.step = W.addAfter(t, s.id, tl("New step")).id; }, { focus: "wfStepName" }) }, "Add a step after it"),
        t.start !== s.id ? el("button", { type: "button", id: "wfStartHere", onclick: () => change(() => { t.start = s.id; }, { focus: "wfStepHead" }) }, "Start the job here") : el("span.wfHint", {}, "Jobs start here."),
        t.steps.length > 1 ? el("button", { type: "button", id: "wfDropStep", onclick: () => change(() => { const i = t.steps.indexOf(s); W.remove(t, s.id); d.step = (t.steps[Math.max(0, i - 1)] || {}).id || null; }, { focus: "wfStepHead" }) }, "Remove the step") : null));
    return box;
  }

  const TYPES = { text: "Text", long: "Long text", number: "Number", date: "Date", choice: "Choice", yesno: "Yes or no" };
  function fieldsPanel(t) {
    const box = el("fieldset.wfRows", { id: "wfFields" }, el("legend", {}, "Fields"), el("p.wfHint", {}, "What a job keeps: written when it is created, or on the way."));
    t.fields.forEach((f, i) => {
      const label = el("input", { type: "text", id: `wfLabel${i}`, maxlength: 200, autocomplete: "off", dir: "auto", "aria-label": tl("Name of field {0}", i + 1), value: f.label, oninput: () => change(() => { f.label = label.value; }, { mark: `label${i}`, draw: false }) });
      // Its own name in the JSON follows what it is called while nothing uses it yet.
      label.addEventListener("change", () => { const n = W.idOf(f.label, t.fields.filter(x => x !== f).map(x => x.name), "field"); if (n !== f.name && f.fresh) { W.renameField(t, f.name, n); aside(); } });
      const type = select(W.FIELD_TYPES.map(k => [k, TYPES[k]]), f.type, v => change(() => { f.type = v; if (v === "choice" && !f.options.length) f.options = ["", ""]; }));
      type.id = `wfType${i}`;
      type.setAttribute("aria-label", tl("Kind of field {0}", i + 1));
      const options = f.type === "choice" ? el("textarea", { id: `wfOptions${i}`, rows: Math.min(8, Math.max(3, f.options.length + 1)), dir: "auto", "aria-label": tl("Choices of field {0}, one on each line", i + 1), placeholder: tl("One choice on each line"), value: f.options.join("\n"), oninput: e => change(() => { f.options = e.target.value.split("\n"); }, { mark: `options${i}`, draw: false }) }) : null;
      box.append(el("div.wfFieldRow", {}, label, type, check(`wfRequired${i}`, "Required when the job is created", f.required, on => change(() => { f.required = on; }, { draw: false })), options,
        el("button", { type: "button", id: `wfFieldDrop${i}`, "aria-label": tl("Remove field {0}", i + 1), onclick: () => dropField(t, f) }, "×")));
    });
    return add(box, el("button", { type: "button", id: "wfAddField", onclick: () => change(() => { t.fields.push(fresh({ name: W.idOf("field", t.fields.map(f => f.name), "field"), label: "", type: "text", required: false, options: [] })); }, { focus: `wfLabel${t.fields.length}` }) }, "Add a field"));
  }
  /** A field made in this sitting: its name may still follow its label. Kept out of what is written. */
  const fresh = f => Object.defineProperty(f, "fresh", { value: true, enumerable: false });
  function dropField(t, f) {
    const uses = t.steps.filter(s => JSON.stringify([s.settings, s.instructions || ""]).includes(`field.${f.name}`) || s.needs.includes(f.name) || (s.settings.into && f.name in s.settings.into)).map(s => s.name)
      .concat(t.paths.filter(p => p.when && p.when.property === `field.${f.name}`).map(p => W.find(t, p.from)?.name));
    const go = () => change(() => {
      t.fields = t.fields.filter(x => x !== f);
      for (const s of t.steps) { s.needs = s.needs.filter(n => n !== f.name); if (s.settings.into) delete s.settings.into[f.name]; if (s.settings.values) delete s.settings.values[`field.${f.name}`]; }
      for (const p of t.paths) if (p.when && p.when.property === `field.${f.name}`) p.when = { property: "job.priority", is: "=", value: "high" };
    }, { focus: "wfAddField" });
    if (!uses.length) { go(); return; }
    P.ask("Remove the field?", [f.label, "Steps use it, and will go on without it. A condition on it asks about the priority instead."], "Remove the field", true).then(yes => yes && go());
  }

  function templatePanel(t) {
    const name = el("input", { type: "text", maxlength: 200, autocomplete: "off", dir: "auto", value: t.name, oninput: () => change(() => { t.name = name.value; }, { mark: "tname", draw: false }) });
    const words = el("textarea", { rows: 2, maxlength: 2000, dir: "auto", value: t.description, oninput: () => change(() => { t.description = words.value; }, { mark: "twords", draw: false }) });
    const days = el("input", { type: "text", inputmode: "numeric", maxlength: 4, autocomplete: "off", dir: "ltr", value: t.dueDays ?? "", oninput: () => { const v = days.value.trim(); change(() => { t.dueDays = !v ? null : /^\d{1,4}$/.test(v) && Number(v) <= 3650 ? Number(v) : v; }, { mark: "tdays", draw: false }); },
      onchange: () => { if (t.dueDays !== null && !Number.isInteger(t.dueDays)) wrong(days, WHY["bad-days"]); } });
    const who = picker("wfGiven0", "Its jobs are given to", t.assign, { changed: v => change(() => { t.assign = v; }, { mark: "twho", draw: false }) });
    return el("details.wfPanel", { id: "wfTemplatePanel" }, el("summary", { id: "wfTemplateHead" }, "The template and its fields"), field("wfTName", "Name", name), field("wfTWords", "What it is for", words),
      el("div.wfPair", {}, field("wfTPriority", "Priority", select(W.PRIORITIES.map(p => [p, PRIORITY[p]]), t.priority, v => change(() => { t.priority = v; }, { draw: false }))), field("wfTDays", "Due after so many days", days)), who.box,
      check("wfTPlace", "Ask for the place when a job is created", t.asksLocation, on => change(() => { t.asksLocation = on; }, { draw: false })), fieldsPanel(t));
  }
  /** Who may do what in the whole workflow. */
  let known = null;
  function rightsPanel() {
    const box = el("details.wfPanel", { id: "wfRights" }, el("summary", { id: "wfRightsHead" }, "Who may do what")), some = el("div");
    const draw = got => {
      const known = [...got.groups];
      for (const id of [...d.doc.managers, ...d.doc.creators]) if (!known.some(g => same(g.id, id))) known.push({ id, title: id });
      if (!known.length) { some.append(el("p.wfHint", {}, "You are in no group. Make one to give its members a part in this workflow.")); return; }
      const part = (key, title, hint) => el("fieldset.wfRows", {}, el("legend", {}, title), el("p.wfHint", {}, hint), list(d.doc[key]).map((id, i) => { const g = known.find(x => same(x.id, id)); return el("div.wfGroup", {}, el("span", { translate: "no", dir: "auto" }, g.title), el("button", { type: "button", id: `wf_${key}${i}`, "aria-label": tl("Remove {0}", g.title), onclick: () => change(() => { d.doc[key] = d.doc[key].filter(x => x !== id); }, { focus: `wfAdd_${key}` }) }, "×")); }),
        Object.assign(select([["", tl("Add a group…"), true], ...known.filter(g => !d.doc[key].some(x => same(x, g.id))).map(g => [g.id, g.title, true])], "", v => { if (v) change(() => { d.doc[key] = [...d.doc[key], v]; }, { focus: `wfAdd_${key}` }); }), { id: `wfAdd_${key}`, ariaLabel: tl("Add a group: {0}", tl(title)) }));
      some.append(part("creators", "Create jobs", "With no group chosen, everybody who may open the workflow creates jobs."), part("managers", "Manage jobs", "They give, skip and move steps and remove jobs, as whoever edits the workflow does."));
    };
    // Drawn at once when the groups are known, so that what has the focus is there to take it.
    if (known) draw(known); else P.groups().then(got => { known = got; draw(got); });
    return add(box, el("p.wfHint", {}, "Everybody the item is shared with sees its jobs."), some);
  }
  const same = (a, b) => String(a).replace(/-/g, "").toLowerCase() === String(b).replace(/-/g, "").toLowerCase();

  // ------------------------------------------------------------------------------------------------- the page

  /** What follows a change without taking a field away from under the reader: the bar, the list, the drawing and what is missing. */
  /** The buttons that cannot be used now keep the focus they have; the state is said when it changes and not with each letter. */
  function stands() {
    const off = (id, on) => $(id).setAttribute("aria-disabled", String(on)), words = d.saving ? "Saving…" : dirty() ? "Unsaved changes" : "Saved";
    off("wfSaveDesign", d.saving || !dirty()); off("wfUndo", !d.undo.length); off("wfRedo", !d.redo.length);
    if (d.said !== words || !$("wfDesignState").textContent) { d.said = words; $("wfDesignState").textContent = words; }
  }
  function aside() {
    const t = now();
    stands();
    const which = $("wfWhich"), option = which && [...which.options].find(o => o.value === t?.id);
    if (option) option.textContent = t.name || "…";
    if (!t) return;
    const bad = problems(t), of = id => bad.filter(b => b.step === id);
    $("wfMissing").replaceChildren(...(bad.length ? [el("p", {}, "Before it can be used:"), el("ul", {}, bad.map((b, i) => el("li", {}, b.step ? [el("button.wfLink", { type: "button", id: `wfBad${i}`, translate: "no", dir: "auto", onclick: () => fault(t, b) }, W.find(t, b.step).name || tl("A step with no name")), " ", el("span", {}, WHY[b.why])] : el("button.wfLink", { type: "button", id: `wfBad${i}`, onclick: () => fault(t, b) }, WHY[b.why]))))] : []));
    $("wfMissing").hidden = !bad.length;
    P.keep(() => $("wfSteps").replaceChildren(...t.steps.map((s, i) => el("li", {}, el("button", { type: "button", id: `wfStep_${s.id}`, "aria-current": s.id === d.step ? "true" : null, onclick: () => choose(s.id) }, el("span.wfStepNumber", { "aria-hidden": "true" }, i + 1), el("span", {}, el("bdi", { translate: "no" }, s.name || "…"), el("span.wfHint", {}, KIND[s.kind], of(s.id).length ? [" · ", el("span.bad", {}, "Something is missing")] : null)))))));
    $("wfDrawing").replaceChildren(P.diagram(t, { mark: s => (s.id === d.step ? "here" : of(s.id).length ? "failed" : ""), press: choose }));
  }
  /** Where a problem is mended: the field, brought up and given the focus. */
  function fault(t, b, mark = false) {
    d.template = t.id;
    if (b.step) d.step = b.step;
    redraw("wfStepHead");
    if (!b.step) $("wfTemplatePanel").open = true;
    const s = b.step && W.find(t, b.step), row = b.why === "no-parameter" ? Object.keys(s.settings.parameters || {}).indexOf(lacks(s)[0]) : -1;
    const id = { "no-name": "wfTName", "no-label": `wfLabel${b.at}`, "no-options": `wfOptions${b.at}`, "bad-days": "wfTDays", "no-steps": "wfTemplateHead", "step-no-name": "wfStepName", "no-target": `wfWayTo${b.at}`, "no-answers": "wfAddWay", "answer-no-words": `wfAnswer${b.at}`,
      "no-ways": "wfAddWay", "two-otherwise": `wfIf${b.at}`, "no-otherwise": "wfAddWay", "no-value": `wfValue${b.at}`, "no-url": "wfUrl", "no-tool": "wfPickTool", "no-task": "wfTask", "no-notebook": "wfPickNotebook", "no-template": "wfOther", "no-parameter": row >= 0 ? `wfParamsV${row}` : "wfParamsAdd",
      nobody: s && s.assign.to === "group" ? "wfWhoGroup" : "wfWhoName" }[b.why];
    const to = id && $(id);
    // What a tool takes is there once its service has answered.
    if (!to) { d.wants = id || null; return; }
    if (mark && to.matches("input, select, textarea")) wrong(to, WHY[b.why]); else to.focus();
  }
  function choose(id) { d.step = id; d.mark = ""; redraw("wfStepHead"); }

  function redraw(focus = null) {
    const open = Object.fromEntries(["wfTemplatePanel", "wfRights"].map(id => [id, $(id)?.open])), scroll = $("wfDrawing")?.scrollTop || 0;
    if (!d.doc.templates.some(t => t.id === d.template)) d.template = d.doc.templates[0]?.id || null;
    const t = now();
    if (t) whole(t);
    if (t && !t.steps.some(s => s.id === d.step)) d.step = t.start || t.steps[0]?.id || null;
    P.keep(() => {
      const bar = el("div.wfDesignBar", { role: "toolbar", "aria-label": "Design" },
        d.doc.templates.length ? [el("label", { for: "wfWhich" }, "Template"), Object.assign(select(d.doc.templates.map(x => [x.id, x.name || "…", true]), d.template, v => { d.template = v; d.step = null; redraw("wfWhich"); }), { id: "wfWhich" })] : null,
        el("button", { type: "button", id: "wfAddTemplate", onclick: addTemplate }, "New template…"), t ? el("button", { type: "button", id: "wfDropTemplate", onclick: dropTemplate }, "Remove template…") : null,
        el("span.wfEnd", {}, el("span.wfHint", { id: "wfDesignState", role: "status" }), el("button", { type: "button", id: "wfUndo", onclick: () => back(d.undo, d.redo, "Undone.") }, "Undo"), el("button", { type: "button", id: "wfRedo", onclick: () => back(d.redo, d.undo, "Done again.") }, "Redo"), el("button.primary", { type: "button", id: "wfSaveDesign", onclick: save }, "Save")));
      const runs = P.state.about.runsAs;
      d.box.replaceChildren(el("h2.vh", {}, "Design"), bar, el("div.wfMissing", { id: "wfMissing", hidden: true }));
      if (!t) { d.box.append(el("div.wfNoneAtAll", {}, el("h2", {}, "No templates yet"), el("p", {}, "A template says which steps a job goes through, who does each, and what is written down on the way."), el("p", {}, el("button.primary", { type: "button", id: "wfFirst", onclick: addTemplate }, "New template…"))), rightsPanel()); stands(); return; }
      const template = templatePanel(t), rights = rightsPanel(), step = W.find(t, d.step);
      template.open = !!open.wfTemplatePanel; rights.open = !!open.wfRights;
      d.box.append(el("div.wfDesignGrid", {}, el("div.wfDesignSide", {}, el("h3", { id: "wfStepsHead" }, "Steps"), el("ol.wfSteps", { id: "wfSteps", "aria-labelledby": "wfStepsHead" }), template, rights, t.steps.some(s => ["webhook", "tool", "notebook", "job"].includes(s.kind)) ? el("p.wfHint", {}, runs ? el("span", { translate: "no", dir: "auto" }, tl("What the server does in new jobs, it does with the rights of {0}. When you save, it is with yours.", runs)) : "When you save, what the server does in new jobs is done with your rights.") : null),
        el("div.wfDrawing", { id: "wfDrawing", tabindex: 0, role: "group", "aria-label": tl("Drawing of the steps; the list of steps says the same") }), step ? stepPanel(step) : el("div")));
      aside();
      $("wfDrawing").scrollTop = scroll;
    }, focus || "wfStepHead");
    if (focus) { const to = $(focus); if (to) { to.focus({ preventScroll: false }); if (focus === "wfStepName") to.select(); } }
    names();
  }
  /** A notebook is kept by its id, and shown by its title. */
  async function names() {
    const a = $("wfNotebookName");
    if (!a) return;
    try { a.textContent = (await api(`/sharing/rest/content/items/${encodeURIComponent(a.textContent)}?f=json`)).title; } catch { /* its id stays */ }
  }

  function addTemplate() {
    const name = el("input", { type: "text", maxlength: 200, autocomplete: "off", dir: "auto" }), t = now();
    let from = "blank";
    const kinds = [["blank", "Two steps", "Something to do, and a question whether it is done well."], ["inspection", "An inspection", "A place is visited, what is found is written down, and what is broken is repaired."], ["review", "A data review", "Data is edited, checked in two ways at once, and accepted or edited again."], ...(t ? [["copy", "A copy of this template", null]] : [])];
    const box = dialog("New template", [field("wfTemplateName", "Name", name), el("fieldset", {}, el("legend", {}, "Start from"), kinds.map(([k, words, hint], i) => { const r = el("input", { type: "radio", name: "wfFrom", id: `wfFrom${i}`, onchange: () => { from = k; } }); r.checked = !i; return el("div.wfCheck", {}, r, el("label", { for: `wfFrom${i}` }, el("b", {}, words), hint ? el("span.wfHint", {}, hint) : null)); }))],
      [closes(), el("button.primary", { type: "button", onclick: () => {
        if (!name.value.trim()) { wrong(name, "Give the template a name."); return; }
        box.close();
        const ids = d.doc.templates.map(x => x.id);
        change(() => { const made = from === "copy" ? { ...W.copy(t), id: W.idOf(name.value, ids, "template"), name: name.value.trim() } : W.example(from, name.value.trim(), ids, tl); d.doc.templates.push(whole(made)); d.template = made.id; d.step = made.start; }, { focus: "wfStepHead" });
      } }, "Add the template")]);
    name.focus();
  }
  async function dropTemplate() {
    const t = now(), uses = d.doc.templates.filter(o => o !== t && o.steps.some(s => s.kind === "job" && s.settings.template === t.id));
    if (!(await P.ask("Remove the template?", [t.name, uses.length ? "Another template creates jobs of it: choose another one there. Jobs that were created from it go on as they were." : "Jobs that were created from it go on as they were."], "Remove the template", true))) return;
    change(() => { d.doc.templates = d.doc.templates.filter(x => x !== t); d.template = null; d.step = null; }, { focus: "wfAddTemplate" });
  }

  async function save() {
    if (d.saving || !dirty()) return;
    // The first thing the server would refuse is shown where it is, in the template it is in.
    const bad = d.doc.templates.map(t => [t, problems(t)[0]]).find(([, p]) => p);
    if (bad) { fault(bad[0], bad[1], true); say(tl("It cannot be saved yet. “{0}”: {1}", bad[1].step ? W.find(bad[0], bad[1].step).name || bad[0].name : bad[0].name, tl(WHY[bad[1].why])), true); d.refused = true; return; }
    d.saving = true;
    const sent = text(), item = `/sharing/rest/content/items/${P.ITEM_ID}?f=json`;
    aside();
    try {
      const was = await api(item);
      if (was.modified !== d.modified && !(await theirs())) { d.saving = false; aside(); return; }
      await api(`/sharing/rest/content/users/${encodeURIComponent(was.owner)}/items/${P.ITEM_ID}/update`, { form: { text: sent } });
      d.modified = (await api(item)).modified;
      d.saved = sent;
      await P.reload();
      say("");
      const names = c => tl(c.to === "group" ? "The members of {0} cannot open this workflow. Share the item with the group first." : "{0} cannot open this workflow. Share the item with them first.", c.title || c.name);
      const cannot = (await api(`/content/workflows/${encodeURIComponent(P.ITEM_ID)}/reach`, { json: {} }).catch(() => ({ cannot: [] }))).cannot;
      if (cannot.length) say(`${tl("It is saved, but a step is given to somebody who cannot come to it.")} ${cannot.slice(0, 3).map(names).join(" ")}`, true, P.shareLink());
    } catch (e) { P.went("It was not saved: {0}", e); }
    d.saving = false;
    aside();
  }
  /** Somebody saved it meanwhile: true when theirs is to be written over, or when nothing of the design changed. */
  async function theirs() {
    const got = await api(`/content/workflows/${encodeURIComponent(P.ITEM_ID)}`), other = { doc: W.copy(got.workflow) };
    other.doc.templates = list(other.doc.templates).map(whole); other.doc.managers = list(other.doc.managers); other.doc.creators = list(other.doc.creators);
    if (JSON.stringify(W.written(other.doc)) === d.saved) return true;
    return P.ask("Somebody else saved the design", ["It was saved after you opened it. Yours would replace theirs."], "Save mine", true);
  }

  async function open(box) {
    d.box = box;
    if (!d.doc || !dirty()) {
      load(P.state.about.workflow);
      d.template = d.template || d.doc.templates[0]?.id || null;
      try { d.modified = (await api(`/sharing/rest/content/items/${P.ITEM_ID}?f=json`)).modified; } catch { d.modified = 0; }
    }
    if (!box.isConnected) return;
    redraw("wfWhich");
    learn();
  }
  document.addEventListener("keydown", e => {
    if (!d.box || !d.box.isConnected || document.querySelector("dialog[open]") || !(e.ctrlKey || e.metaKey) || e.altKey) return;
    const key = /^[a-z]$/i.test(e.key) ? e.key.toLowerCase() : e.code.replace(/^Key/, "").toLowerCase(), typing = e.target.matches && e.target.matches("input[type=text], input[type=search], textarea");
    if (key === "s") { e.preventDefault(); save(); }
    // In a field the browser's own undo goes letter by letter.
    else if (!typing && key === "z") { e.preventDefault(); if (e.shiftKey) back(d.redo, d.undo, "Done again."); else back(d.undo, d.redo, "Undone."); }
    else if (!typing && key === "y") { e.preventDefault(); back(d.redo, d.undo, "Done again."); }
  });

  window.GraticulaWorkflowDesign = { open, dirty: () => !!d.box && dirty() };
})();
