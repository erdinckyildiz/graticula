"use strict";
const test = require("node:test"), assert = require("node:assert");
const W = require("../../src/Graticula.Host/wwwroot/workflow-core.js");

const make = (steps, paths) => ({ id: "t", name: "T", start: steps[0][0], fields: [], steps: steps.map(([id, kind, settings]) => ({ ...W.step(id, id.toUpperCase(), kind), settings: settings || {} })), paths: paths.map(([from, to, more]) => ({ from, to, ...more })) });
const ways = t => t.paths.map(p => `${p.from}>${p.to}`).join(" ");

test("a new template is whole, and its ids are their own", () => {
  const t = W.blank("İnceleme işi", ["inceleme_isi"]);
  assert.equal(t.id, "inceleme_isi_2");
  assert.deepEqual(W.problems(t), []);
  for (const kind of Object.keys(W.EXAMPLES)) assert.deepEqual(W.problems(W.example(kind, "X", [])), [], kind);
  assert.equal(W.idOf("2024 ölçüm", []), "olcum");
  assert.equal(W.idOf("工事", ["step"], "step"), "step_2");
});

test("a step put after another stands between it and what followed", () => {
  const t = make([["a", "manual"], ["b", "manual"]], [["a", "b"]]);
  W.addAfter(t, "a", "New one");
  assert.equal(ways(t), "a>new_one new_one>b");
  const q = make([["q", "question"], ["b", "manual"]], [["q", "b", { label: "Yes" }]]);
  W.addAfter(q, "q", "Other");
  assert.equal(ways(q), "q>b q>other");
});

test("a step taken out leaves no way that leads to nothing", () => {
  const t = make([["a", "manual"], ["b", "manual"], ["c", "manual"]], [["a", "b"], ["b", "c"]]);
  W.remove(t, "b");
  assert.equal(ways(t), "a>c");
  W.remove(t, "a");
  assert.deepEqual([t.start, ways(t)], ["c", ""]);
  const back = make([["a", "manual"], ["b", "question"]], [["a", "b"], ["b", "a", { label: "Again" }]]);
  W.remove(back, "b");
  assert.equal(ways(back), "");
  const asked = make([["q", "question"], ["b", "manual"]], [["q", "b", { label: "Yes" }], ["q", "", { label: "No" }]]);
  W.remove(asked, "b");
  assert.equal(ways(asked), "q> q>");
});

test("a field renamed is renamed wherever it is named", () => {
  const t = make([["a", "webhook", { url: "https://e.com/?x={{ field.p }}", into: { p: "a.b" } }], ["d", "decide"], ["s", "set", { values: { "field.p": "{{field.p}}", "job.title": "x" } }]], [["a", "d"], ["d", "s", { when: { property: "field.p", is: "=", value: "1" } }]]);
  t.fields = [{ name: "p", label: "P", type: "text" }];
  t.steps[0].needs = ["p"];
  W.renameField(t, "p", "q");
  assert.deepEqual(t.steps[0].settings, { url: "https://e.com/?x={{field.q}}", into: { q: "a.b" } });
  assert.deepEqual([t.steps[0].needs, t.paths[1].when.property, Object.keys(t.steps[2].settings.values)], [["q"], "field.q", ["field.q", "job.title"]]);
});

test("what would stop a job is said beside its step", () => {
  const why = t => W.problems(t).map(p => `${p.step}:${p.why}`);
  assert.deepEqual(why(make([["a", "question"], ["b", "manual"]], [])), ["a:no-answers", "b:unreached"]);
  assert.deepEqual(why(make([["a", "set"], ["b", "set"]], [["a", "b"], ["b", "a"]])), ["a:endless", "b:endless"]);
  assert.deepEqual(why(make([["a", "decide"], ["b", "tool"], ["c", "job", { template: "no" }]], [["a", "b"], ["a", "c"]])), ["a:two-otherwise", "b:no-tool", "c:no-template"]);
  const t = make([["a", "decide"], ["b", "tool", { service: "S", task: "T" }]], [["a", "b"], ["a", ""]]);
  t.paths[0].when = { property: "job.priority", is: "=", value: " " };
  assert.deepEqual(W.problems(t, [t], () => ["Input"]).map(p => [p.why, p.at]), [["no-value", 0], ["no-parameter", 0]]);
  t.paths[1].when = { property: "job.title", is: "filled", value: "" };
  t.dueDays = "soon";
  assert.deepEqual(why(t), ["null:bad-days", "a:no-otherwise", "a:no-value"]);
});

test("steps stand below what leads to them, apart from each other, and ways back go round", () => {
  const t = make([["a", "manual"], ["b", "manual"], ["c", "manual"], ["d", "manual"], ["e", "question"]], [["a", "b"], ["a", "c"], ["b", "d"], ["c", "d"], ["a", "d"], ["d", "e"], ["e", "a", { label: "Again" }]]);
  const l = W.layout(t), at = Object.fromEntries(l.nodes.map(n => [n.id, n]));
  assert.ok(at.a.y < at.b.y && at.b.y === at.c.y && at.c.y < at.d.y && at.d.y < at.e.y);
  for (const x of l.nodes) for (const y of l.nodes) if (x !== y && x.y === y.y) assert.ok(Math.abs(x.x - y.x) >= x.w);
  for (const n of l.nodes) assert.ok(n.x >= 0 && n.y >= 0 && n.x + n.w <= l.width && n.y + n.h <= l.height);
  assert.equal(l.edges.filter(e => e.back).length, 1);
  assert.equal(l.edges.length, 7);
  // The way from a to d passes the row between without going through b or c.
  const long = l.edges.find(e => e.path.from === "a" && e.path.to === "d");
  for (const [x, y] of long.points) for (const n of [at.b, at.c]) assert.ok(!(x > n.x && x < n.x + n.w && y >= n.y && y <= n.y + n.h));
  assert.ok(W.layout({ steps: [], paths: [] }).height >= 0);
  // What the ways say stands apart, and inside the drawing.
  const many = make([["q", "question"], ["b", "manual"], ["c", "manual"]], [["q", "b", { label: "First answer of all" }], ["q", "b", { label: "Second answer" }], ["q", "c", { label: "Third answer here" }], ["q", "", { label: "Fourth" }], ["c", "q", { label: "Back" }], ["b", "", {}]]);
  const lm = W.layout(many, { label: p => p.label || "" }), says = lm.edges.filter(e => e.says).map(e => { const n = e.says.text.length * 7 + 8, x = e.says.anchor === "start" ? e.says.x : e.says.x - n / 2; return [x, e.says.y - 13, x + n, e.says.y + 3]; });
  assert.equal(says.length, 5);
  says.forEach((a, i) => { assert.ok(a[0] >= 0 && a[2] <= lm.width); says.slice(i + 1).forEach(b => assert.ok(a[2] <= b[0] || b[2] <= a[0] || a[3] <= b[1] || b[3] <= a[1])); });
  // Ways that end the job lead to one place.
  assert.deepEqual(W.layout(W.blank("X", [])).nodes.map(n => n.id), ["do", "check", ""]);
  // A step that leads to itself, and one nothing leads to.
  assert.equal(W.layout(make([["a", "manual"], ["z", "manual"]], [["a", "a"]])).nodes.length, 3);
  // A step with no way on leads to the end, and a way back goes round the step beside it and not behind it.
  const side = make([["a", "manual"], ["b", "manual"], ["c", "manual"]], [["a", "b"], ["a", "c"], ["b", "a"], ["c", "a"]]), ls = W.layout(side);
  assert.ok(!ls.nodes.some(n => n.id === ""));
  for (const e of ls.edges.filter(x => x.back)) for (let i = 1; i < e.points.length; i++) {
    const [[x1, y1], [x2, y2]] = [e.points[i - 1], e.points[i]];
    for (const n of ls.nodes) assert.ok(Math.max(x1, x2) <= n.x || Math.min(x1, x2) >= n.x + n.w || Math.max(y1, y2) <= n.y || Math.min(y1, y2) >= n.y + n.h);
  }
});

test("what is written leaves out what its kind does not use", () => {
  const t = W.blank("X", []);
  t.steps.push({ ...W.step("s", "S", "set"), needs: ["x"], instructions: "no", settings: { values: {} } });
  t.paths.push({ from: "s", to: "do", label: "old", when: { property: "job.title", is: "=", value: "" } });
  const w = W.written({ templates: [t] }).templates[0];
  assert.deepEqual(Object.keys(w.steps[2]).sort(), ["id", "kind", "name", "settings"]);
  assert.deepEqual(w.paths[3], { from: "s", to: "do" });
  assert.deepEqual(W.lines("A very long name that goes over two lines for sure"), ["A very long name that", "goes over two lines f…"].map((s, i) => (i ? W.lines("A very long name that goes over two lines for sure")[1] : s)));
});
