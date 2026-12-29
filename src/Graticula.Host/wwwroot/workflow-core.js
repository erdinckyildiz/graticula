/*
  What Studio's workflow pages know without a page — ADR-387 §5.6: a new template, the edits of its steps that keep its paths
  whole, what is missing from it, and where its steps stand in a drawing. No document and no server, so that Node tests it.
*/
(function (root) {
  "use strict";

  const PRIORITIES = ["low", "medium", "high", "critical"];
  const KINDS = ["manual", "question", "open", "location", "decide", "set", "webhook", "tool", "notebook", "job"];
  const AUTOMATIC = new Set(["decide", "set", "webhook", "tool", "notebook", "job"]);
  const COMPARISONS = ["=", "!=", "<", "<=", ">", ">=", "contains", "empty", "filled"];
  const FIELD_TYPES = ["text", "long", "number", "date", "choice", "yesno"];
  const list = v => (Array.isArray(v) ? v : []);
  const copy = v => JSON.parse(JSON.stringify(v));

  /** A name as an id: letters, digits and _, starting with a letter, and not one of those there are. */
  function idOf(name, taken, fallback = "x") {
    let base = String(name || "").normalize("NFKD").replace(/[\u0300-\u036f]/g, "").replace(/ı/g, "i").replace(/[^A-Za-z0-9]+/g, "_").replace(/^[^A-Za-z]+|_+$/g, "").toLowerCase().slice(0, 40);
    if (!base) base = fallback;
    const had = new Set(taken);
    if (!had.has(base)) return base;
    for (let i = 2; ; i++) if (!had.has(`${base}_${i}`)) return `${base}_${i}`;
  }

  const step = (id, name, kind = "manual") => ({ id, name, kind, assign: { to: "anyone" }, settings: {} });

  /** A template to start from: the steps most jobs have. */
  function blank(name, taken, say = s => s) {
    return {
      id: idOf(name, taken, "template"), name, description: "", priority: "medium", dueDays: null, assign: { to: "anyone" }, asksLocation: false, fields: [], start: "do",
      steps: [step("do", say("Do the work")), step("check", say("Is it done well?"), "question")],
      paths: [{ from: "do", to: "check" }, { from: "check", to: "", label: say("Yes") }, { from: "check", to: "do", label: say("No, once more") }],
    };
  }

  /** Templates that show what can be done: each whole, to be changed. */
  const EXAMPLES = {
    inspection: (t, say) => {
      t.asksLocation = true; t.dueDays = 14;
      t.fields = [{ name: "found", label: say("What was found"), type: "long", required: false }, { name: "condition", label: say("Condition"), type: "choice", required: false, options: [say("Good"), say("Worn"), say("Broken")] }];
      t.steps = [{ ...step("visit", say("Visit the place")), instructions: say("Go to the place, write down what you find and add a photo."), needs: ["found", "condition"], needsFile: true }, step("way", say("Does it need repair?"), "decide"),
        step("repair", say("Repair it")), { ...step("approve", say("Is the report complete?"), "question"), assign: { to: "creator" } }];
      t.start = "visit";
      t.paths = [{ from: "visit", to: "way" }, { from: "way", to: "repair", when: { property: "field.condition", is: "=", value: say("Broken") } }, { from: "way", to: "approve" }, { from: "repair", to: "approve" },
        { from: "approve", to: "", label: say("Yes") }, { from: "approve", to: "visit", label: say("No, visit it again") }];
    },
    review: (t, say) => {
      t.fields = [{ name: "layer", label: say("Address of the layer"), type: "text", required: true }, { name: "remarks", label: say("Remarks"), type: "long", required: false }];
      t.steps = [{ ...step("edit", say("Edit the data")), instructions: say("Make the changes in the layer, then say that you are done.") }, step("geometry", say("Check the shapes")), step("attributes", say("Check the attributes")),
        { ...step("accept", say("Is the edit accepted?"), "question"), join: true, assign: { to: "creator" } }, step("again", say("Raise the priority"), "set")];
      t.steps[4].settings = { values: { "job.priority": "high" } };
      t.start = "edit";
      t.paths = [{ from: "edit", to: "geometry" }, { from: "edit", to: "attributes" }, { from: "geometry", to: "accept" }, { from: "attributes", to: "accept" }, { from: "accept", to: "", label: say("Yes") }, { from: "accept", to: "again", label: say("No, edit it again") }, { from: "again", to: "edit" }];
    },
  };
  function example(kind, name, taken, say = s => s) {
    const t = blank(name, taken, say);
    if (EXAMPLES[kind]) EXAMPLES[kind](t, say);
    return t;
  }

  const after = (t, id) => list(t.paths).filter(p => p.from === id);
  const find = (t, id) => list(t.steps).find(s => s.id === id) || null;

  /** Every step that can be come to from a step, itself only when a way leads back to it. */
  function reached(t, id) {
    const seen = new Set(), next = [id];
    while (next.length) for (const p of after(t, next.pop())) if (p.to && !seen.has(p.to)) { seen.add(p.to); next.push(p.to); }
    return seen;
  }

  /** A step put after another, taking over where that one led when there was one way on. */
  function addAfter(t, id, name, kind = "manual") {
    const made = step(idOf(name, t.steps.map(s => s.id), "step"), name, kind), from = find(t, id), at = t.steps.indexOf(from);
    t.steps.splice(at < 0 ? t.steps.length : at + 1, 0, made);
    if (!from) { if (!t.start) t.start = made.id; return made; }
    const on = after(t, id);
    if (on.length === 1 && !["question", "decide"].includes(from.kind)) { t.paths.push({ from: made.id, to: on[0].to }); on[0].to = made.id; }
    else t.paths.push({ from: id, to: made.id, ...(from.kind === "question" ? { label: "" } : {}) });
    return made;
  }

  /** A step taken out: what led to it leads on to what followed it. */
  function remove(t, id) {
    const on = after(t, id).filter(p => p.to !== id), to = on[0]?.to || null, asks = new Set(t.steps.filter(s => ["question", "decide"].includes(s.kind)).map(s => s.id));
    const kept = [];
    for (const p of t.paths) {
      if (p.from === id) continue;
      if (p.to !== id) { kept.push(p); continue; }
      // An answer stays an answer: one that led nowhere else ends the job.
      const next = asks.has(p.from) ? { ...p, to: to || "" } : to && to !== p.from ? { ...p, to } : null;
      if (next && !kept.concat(t.paths).some(x => x !== p && x.from === next.from && x.to === next.to && (x.label || "") === (next.label || "") && !x.when)) kept.push(next);
    }
    t.paths = kept;
    t.steps = t.steps.filter(s => s.id !== id);
    if (t.start === id) t.start = to || t.steps[0]?.id || "";
    for (const p of t.paths) if (p.when && p.when.property === `answer.${id}`) delete p.when;
  }

  /** A field renamed in everything that names it. */
  function renameField(t, was, now) {
    const words = s => s.replace(new RegExp(`\\{\\{\\s*field\\.${was}\\s*\\}\\}`, "g"), `{{field.${now}}}`);
    const deep = v => (typeof v === "string" ? words(v) : Array.isArray(v) ? v.map(deep) : v && typeof v === "object" ? Object.fromEntries(Object.entries(v).map(([k, x]) => [k === `field.${was}` ? `field.${now}` : k, deep(x)])) : v);
    for (const f of t.fields) if (f.name === was) f.name = now;
    for (const s of t.steps) {
      s.settings = deep(s.settings || {});
      if (s.instructions) s.instructions = words(s.instructions);
      s.needs = list(s.needs).map(n => (n === was ? now : n));
      if (s.settings.into && was in s.settings.into) { s.settings.into[now] = s.settings.into[was]; delete s.settings.into[was]; }
    }
    for (const p of t.paths) if (p.when && p.when.property === `field.${was}`) p.when.property = `field.${now}`;
  }

  /**
   * What stops a template from being saved, or a job from going on: `[{ step, why, at }]`, the words' keys and which of the fields
   * or ways it is. `lacks` answers with the values a step's tool needs and is not given, which only its service knows.
   */
  function problems(t, all = [t], lacks = () => []) {
    const out = [], ids = new Set(list(t.steps).map(s => s.id)), from = reached(t, t.start);
    const bad = (why, s = null, at = 0) => out.push({ step: s ? s.id : null, why, at: Math.max(0, at) });
    if (!String(t.name || "").trim()) bad("no-name");
    if (!list(t.steps).length) bad("no-steps");
    if (t.dueDays !== null && t.dueDays !== undefined && t.dueDays !== "" && !(Number.isInteger(t.dueDays) && t.dueDays >= 0 && t.dueDays <= 3650)) bad("bad-days");
    list(t.fields).forEach((f, i) => {
      if (!String(f.label || "").trim()) bad("no-label", null, i);
      if (f.type === "choice" && !list(f.options).some(o => String(o).trim())) bad("no-options", null, i);
    });
    for (const s of list(t.steps)) {
      const on = after(t, s.id), x = s.settings || {};
      if (!String(s.name || "").trim()) bad("step-no-name", s);
      if (s.id !== t.start && !from.has(s.id)) bad("unreached", s);
      if (on.some(p => p.to && !ids.has(p.to))) bad("no-target", s, on.findIndex(p => p.to && !ids.has(p.to)));
      if (s.kind === "question" && !on.length) bad("no-answers", s);
      if (s.kind === "question" && on.some(p => !String(p.label || "").trim())) bad("answer-no-words", s, on.findIndex(p => !String(p.label || "").trim()));
      if (s.kind === "decide" && !on.length) bad("no-ways", s);
      if (s.kind === "decide" && on.filter(p => !p.when).length > 1) bad("two-otherwise", s, on.findLastIndex(p => !p.when));
      // Without it a job that fits no way stops there, and somebody has to come and move it.
      if (s.kind === "decide" && on.length && !on.some(p => !p.when)) bad("no-otherwise", s);
      const empty = p => p.when && !["empty", "filled"].includes(p.when.is) && !String(p.when.value ?? "").trim();
      if (s.kind === "decide" && on.some(empty)) bad("no-value", s, on.findIndex(empty));
      if (["webhook", "open"].includes(s.kind) && !String(x.url || "").trim()) bad("no-url", s);
      if (s.kind === "tool" && (!x.service || !x.task)) bad(x.service ? "no-task" : "no-tool", s);
      if (s.kind === "tool" && x.service && x.task && lacks(s).length) bad("no-parameter", s);
      if (s.kind === "notebook" && !x.item) bad("no-notebook", s);
      if (s.kind === "job" && !all.some(a => a.id === x.template)) bad("no-template", s);
      if (!AUTOMATIC.has(s.kind) && s.assign && ["member", "group"].includes(s.assign.to) && !s.assign.name) bad("nobody", s);
      if (AUTOMATIC.has(s.kind) && rounds(t, s.id)) bad("endless", s);
    }
    return out;
  }
  /** Whether a step the server does comes back to itself with no person on the way. */
  function rounds(t, id) {
    const seen = new Set(), next = [id];
    while (next.length) for (const p of after(t, next.pop())) {
      if (p.to === id) return true;
      const s = find(t, p.to);
      if (s && AUTOMATIC.has(s.kind) && !seen.has(p.to)) { seen.add(p.to); next.push(p.to); }
    }
    return false;
  }

  /**
   * Where the steps stand, from top to bottom: each below everything that leads to it, but for the ways back. `nodes` have the
   * middle of their top, `edges` the points their line passes; `back` says that a way goes up again. `label` answers with what
   * a way says, and stands where no other is: `says` is `{ text, x, y, anchor }`.
   */
  function layout(t, { w = 176, h = 52, gapX = 28, gapY = 58, label = () => "" } = {}) {
    // A step with no way on ends the job, and is drawn so.
    const ways = list(t.paths).concat(list(t.steps).filter(s => !["question", "decide"].includes(s.kind) && !after(t, s.id).length).map(s => ({ from: s.id, to: "" })));
    const said = new Map(ways.map(p => [p, lines(label(p), 24)[0]])), wide = p => (said.get(p) ? said.get(p).length * 7 + 8 : 0);
    // Ways that end the job lead to one place, drawn as a step of no name.
    const ids = list(t.steps).map(s => s.id).concat(ways.some(p => p.to === "") ? [""] : []), has = new Set(ids);
    const paths = ways.filter(p => has.has(p.from) && has.has(p.to));
    // The ways back: those that meet, going down from the start, a step still being gone down from.
    const mark = new Map(), back = new Set();
    const down = first => {
      const stack = [[first, 0]];
      mark.set(first, 1);
      while (stack.length) {
        const top = stack[stack.length - 1], on = paths.filter(p => p.from === top[0]), p = on[top[1]++];
        if (!p) { mark.set(top[0], 2); stack.pop(); continue; }
        if (mark.get(p.to) === 1) back.add(p); else if (!mark.has(p.to)) { mark.set(p.to, 1); stack.push([p.to, 0]); }
      }
    };
    if (has.has(t.start)) down(t.start);
    for (const id of ids) if (!mark.has(id)) down(id);
    const rank = new Map(ids.map(id => [id, 0]));
    for (let i = 0, moved = true; moved && i <= ids.length; i++) {
      moved = false;
      for (const p of paths) if (!back.has(p) && rank.get(p.to) < rank.get(p.from) + 1) { rank.set(p.to, rank.get(p.from) + 1); moved = true; }
    }
    const rows = [];
    const put = (r, cell) => { (rows[r] ||= []).push(cell); return cell; };
    const cells = new Map(ids.map(id => [id, put(rank.get(id), { id, w, near: [] })]));
    // A way over more than one row passes each between as a narrow place of its own, so that it goes round the steps there.
    const lead = paths.filter(p => !back.has(p)).map(p => {
      const pass = [cells.get(p.from)];
      for (let r = rank.get(p.from) + 1; r < rank.get(p.to); r++) pass.push(put(r, { id: null, w: r === rank.get(p.from) + 1 ? Math.max(14, wide(p)) : 14, near: [] }));
      pass.push(cells.get(p.to));
      for (let i = 1; i < pass.length; i++) { pass[i].near.push(pass[i - 1]); pass[i - 1].near.push(pass[i]); }
      return { p, pass };
    });
    const place = () => { for (const row of rows) { const wide = row.reduce((n, c) => n + c.w, 0) + gapX * (row.length - 1); let x = -wide / 2; for (const c of row) { c.x = x + c.w / 2; x += c.w + gapX; } } };
    for (let r = 0; r < rows.length; r++) rows[r] ||= [];
    place();
    for (let turn = 0; turn < 8; turn++) {
      for (const row of turn % 2 ? rows.slice().reverse() : rows) {
        const want = new Map(row.map((c, i) => [c, [c.near.length ? c.near.reduce((n, o) => n + o.x, 0) / c.near.length : c.x, i]]));
        row.sort((a, b) => want.get(a)[0] - want.get(b)[0] || want.get(a)[1] - want.get(b)[1]);
      }
      place();
    }
    const all = rows.flat(), left = Math.min(0, ...all.map(c => c.x - c.w / 2)), right = Math.max(0, ...all.map(c => c.x + c.w / 2));
    const margin = 16, sideStep = 16, side = back.size * sideStep + (back.size ? 12 : 0);
    const X = x => x - left + margin, Y = r => r * (h + gapY) + margin;
    const y = c => Y(rows.findIndex(row => row.includes(c)));
    const edges = lead.map(({ p, pass }) => ({ path: p, back: false, points: [[X(pass[0].x), y(pass[0]) + h], ...pass.slice(1, -1).flatMap(c => [[X(c.x), y(c)], [X(c.x), y(c) + h]]), [X(pass[pass.length - 1].x), y(pass[pass.length - 1])]] }));
    // Round the right side of all; where a step stands to the right in its row, out below it and in above, not behind it.
    const last = c => !rows.find(row => row.includes(c)).some(o => o.id !== null && o.x > c.x);
    [...back].forEach((p, i) => {
      const a = cells.get(p.from), b = cells.get(p.to), out = X(right) + 12 + (i + 1) * sideStep, aside = w / 4 + (i % 4) * 7, step = (i % 3) * 3;
      const from = last(a) ? [[X(a.x) + w / 2, y(a) + h / 2]] : [[X(a.x) + aside, y(a) + h], [X(a.x) + aside, y(a) + h + 8 + step]], to = last(b) ? [[X(b.x) + w / 2, y(b) + h / 2]] : [[X(b.x) + aside, y(b) - 13], [X(b.x) + aside, y(b)]];
      const top = to[0][1], low = from[from.length - 1][1];
      edges.push({ path: p, back: true, out, middle: (top + low) / 2, points: [...from, [out, low], [out, top], ...to] });
    });
    // Beside the first step or place a way comes to, where ways from one step are farthest apart; two in one place stand one over the other.
    const boxes = [], outer = Math.max(0, ...edges.filter(e => e.back).map(e => e.out));
    for (const e of edges) {
      const text = said.get(e.path);
      if (!text) continue;
      const n = wide(e.path), says = e.back ? { text, x: outer + 6, y: e.middle, anchor: "start" } : { text, x: e.points[1][0], y: e.points[1][1] - 20, anchor: "middle" };
      const box = () => { const x = e.back ? says.x : says.x - n / 2; return [x, says.y - 13, x + n, says.y + 3]; };
      while (boxes.some(b => { const c = box(); return b[0] < c[2] && c[0] < b[2] && b[1] < c[3] && c[1] < b[3]; })) says.y -= 16;
      boxes.push(box());
      e.says = says;
    }
    const past = Math.max(0, ...edges.filter(e => e.back && e.says).map(e => wide(e.path) + 10));
    return {
      nodes: ids.map(id => ({ id, x: X(cells.get(id).x) - w / 2, y: y(cells.get(id)), w, h })), edges,
      width: right - left + margin * 2 + side + (back.size ? sideStep : 0) + past, height: Math.max(0, rows.length * (h + gapY) - gapY) + margin * 2,
    };
  }

  /** A name on at most two lines of a width in letters. */
  function lines(name, wide = 22) {
    const words = String(name || "").trim().split(/\s+/), out = [""];
    for (const word of words) {
      if (!out[out.length - 1]) out[out.length - 1] = word;
      else if ((out[out.length - 1] + " " + word).length <= wide) out[out.length - 1] += " " + word;
      else out.push(word);
    }
    const cut = s => (s.length > wide ? s.slice(0, wide - 1) + "…" : s);
    return out.length > 2 ? [cut(out[0]), cut(out[1] + " " + out[2])] : out.map(cut);
  }

  /** What is sent as the item's JSON: what is empty left out, so that a template reads as it was meant. */
  function written(doc) {
    const d = copy(doc);
    d.version = 1;
    for (const t of list(d.templates)) {
      if (t.dueDays === null || t.dueDays === "") delete t.dueDays;
      if (!t.description) delete t.description;
      for (const f of list(t.fields)) { if (f.type !== "choice") delete f.options; else f.options = list(f.options).map(o => String(o).trim()).filter(Boolean); }
      for (const s of list(t.steps)) {
        if (!s.instructions) delete s.instructions;
        if (!list(s.needs).length) delete s.needs;
        if (s.settings && !Object.keys(s.settings).length) delete s.settings;
        if (AUTOMATIC.has(s.kind)) { delete s.needs; delete s.needsFile; delete s.instructions; delete s.assign; }
      }
      for (const p of list(t.paths)) { if (!p.to) delete p.to; const s = find(t, p.from); if (!s || s.kind !== "question") delete p.label; if (!s || s.kind !== "decide") delete p.when; }
    }
    return d;
  }

  const api = { PRIORITIES, KINDS, AUTOMATIC, COMPARISONS, FIELD_TYPES, EXAMPLES, idOf, step, blank, example, after, find, reached, addAfter, remove, renameField, problems, layout, lines, written, copy };
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaWorkflow = api;
})(typeof self !== "undefined" ? self : this);
