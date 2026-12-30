"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "../../src/Graticula.Host/wwwroot");
const N = require(path.join(dir, "notebook-core.js"));
const D = require(path.join(dir, "dashboard-core.js"));

const file = (...cells) => ({ nbformat: 4, nbformat_minor: 4, metadata: { a: 1 }, cells });

test("a notebook is read, changed and written as Jupyter writes one", () => {
  const doc = N.read(file({ cell_type: "markdown", metadata: {}, source: ["# A\n", "b"] }, { cell_type: "code", metadata: { tags: ["x"] }, source: "a = 1\nb", outputs: [{ output_type: "stream" }], execution_count: 4 }));
  assert.deepEqual(doc.cells.map(c => [c.id, c.type, c.source, c.count]), [["cell-0", "markdown", "# A\nb", null], ["cell-1", "code", "a = 1\nb", 4]]);
  const out = N.write(doc);
  assert.deepEqual(out.cells[1].source, ["a = 1\n", "b"]);
  assert.equal(out.cells[0].outputs, undefined);
  assert.deepEqual([out.nbformat, out.nbformat_minor, out.metadata.a], [4, 5, 1]);
  assert.equal(N.read({}).why, "none");
  assert.equal(N.read({ worksheets: [] }).why, "old");
  assert.notEqual(N.read(file({ id: "q", cell_type: "code" }, { id: "q", cell_type: "code" })).cells[1].id, "q");
});

test("cells are put in, moved, copied and taken out", () => {
  const doc = N.blank("T"), [head, code] = doc.cells;
  assert.equal(head.source, "# T");
  const mid = N.insert(doc, "markdown", head.id, "x"), first = N.insert(doc, "code", null);
  assert.deepEqual(doc.cells.map(c => c.id), [first.id, head.id, mid.id, code.id]);
  assert.equal(N.move(doc, first.id, -1), false);
  assert.equal(N.move(doc, code.id, -1), true);
  N.setParameters(code, true);
  const twin = N.duplicate(doc, code.id);
  assert.equal(N.isParameters(code) && !N.isParameters(twin) && twin.source === code.source && twin.id !== code.id, true);
  assert.equal(N.remove(doc, mid.id).at, 4);
  N.retype(code, "markdown");
  assert.equal(N.isParameters(code), false);
});

test("the values of a run are the plain ones the tagged cell names", () => {
  const doc = N.read(file({ cell_type: "code", metadata: { tags: ["parameters"] }, source: "n = 3  # how many\nplace = 'An\\'k # x'\nwhole: bool = True\nq = n * 2\nrate=1_000.5\npath = r'C:\\t'\n  inner = 4" }));
  assert.deepEqual(N.parametersOf(doc), [{ name: "n", kind: "number", value: 3 }, { name: "place", kind: "text", value: "An'k # x" }, { name: "whole", kind: "yes", value: true },
    { name: "rate", kind: "number", value: 1000.5 }, { name: "path", kind: "text", value: "C:\\t" }]);
  assert.deepEqual(N.parametersOf(N.read(file({ cell_type: "code", source: "n = 3" }))), []);
});

test("Python is coloured, and nothing of it is lost", () => {
  const code = "@wraps\ndef f(x):  # hi 'there'\n    return a @ b + x.print(f\"{x}\\\"\") + 1e3 + '''a\nb''' + print(\"open";
  const t = N.tokens(code);
  assert.equal(t.map(x => x[1]).join(""), code);
  const of = k => t.filter(x => x[0] === k).map(x => x[1]);
  assert.deepEqual(of("named"), ["@wraps", "f"]);
  assert.deepEqual(of("word"), ["def", "return"]);
  assert.deepEqual(of("comment"), ["# hi 'there'"]);
  assert.deepEqual(of("known"), ["print"]);
  assert.deepEqual(of("string"), ['f"{x}\\""', "'''a\nb'''", '"open']);
  assert.match(N.painted("a<b"), /a&lt;b/);
});

test("Tab sets lines in and out, and a new line keeps the indent", () => {
  assert.deepEqual(N.indent("ab", 1, 1), { code: "a   b", from: 4, to: 4 });
  assert.deepEqual(N.indent("a\nb\nc", 0, 4), { code: "    a\n    b\nc", from: 4, to: 12 });
  assert.deepEqual(N.indent("    a\n  b", 5, 9, true), { code: "a\nb", from: 1, to: 3 });
  assert.equal(N.newline("  if x:", 7), "\n      ");
  assert.equal(N.newline("  y = 1", 7), "\n  ");
});

test("Markdown is drawn, and what is not safe in it is not", () => {
  const md = s => N.safe(N.markdown(s, { "p.png": { "image/png": "QUJD" } }), D.sanitizeHtml);
  assert.equal(md("# Hi *there*\ntext **bold** `a<b`\nmore"), "<h1>Hi <em>there</em></h1><p>text <strong>bold</strong> <code>a&lt;b</code>\nmore</p>");
  assert.equal(md("- a\n- b\n  - c\n\n1. x\n2. y"), "<ul><li>a</li><li>b<ul><li>c</li></ul></li></ul><ol><li>x</li><li>y</li></ol>");
  assert.equal(md("|a|b|\n|--|-:|\n|1|2|"), '<table><thead><tr><th>a</th><th style="text-align: end">b</th></tr></thead><tbody><tr><td>1</td><td style="text-align: end">2</td></tr></tbody></table>');
  assert.equal(md("```\na\n\n<b>\n```\nend"), "<pre><code>a\n\n&lt;b&gt;</code></pre><p>end</p>");
  assert.match(md("[x](https://a.b/c_d_e)"), /<a href="https:\/\/a\.b\/c_d_e" target="_blank" rel="noopener noreferrer">x<\/a>/);
  assert.equal(md("![p](attachment:p.png)"), '<p><img src="data:image/png;base64,QUJD" alt="p"></p>');
  assert.doesNotMatch(md("[x](javascript:alert(1)) <img src=x onerror=alert(1)> <script>alert(1)</script>"), /javascript|onerror|script/);
  assert.equal(md("snake_case_name and 2 * 3 * 4"), "<p>snake_case_name and 2 * 3 * 4</p>");
  assert.equal(md("Title\n===\n> q\n\n---"), "<h1>Title</h1><blockquote><p>q</p></blockquote><hr>");
  assert.doesNotMatch(N.safe('<img src="data:image/svg+xml;base64,QQ=="><p onclick="x">a</p>', D.sanitizeHtml), /svg|onclick/);
});

test("the richest form of an output is shown, and a terminal's codes are not", () => {
  assert.equal(N.shown({ data: { "text/plain": "x", "text/html": ["<b>", "y</b>"] } }).value, "<b>y</b>");
  assert.equal(N.shown({ data: { "text/plain": "x", [N.MAP]: { layers: [] } } }).form, N.MAP);
  assert.equal(N.shown({ data: {} }), null);
  assert.equal(N.plain("\u001b[31mred\u001b[0m\n10%\r20%\rdone\nz"), "red\ndone\nz");
});

test("a schedule goes to the portal's fields and back", () => {
  for (const w of [{ every: "hour", minute: 15 }, { every: "day", hour: 2, minute: 0 }, { every: "week", hour: 9, minute: 30, weekday: "FRI" }, { every: "month", hour: 1, minute: 5, day: 28 }])
    assert.deepEqual(N.whenOf(N.fieldsOf(w)), w);
  assert.equal(N.whenOf({ minute: "0/15", hour: "*", dayOfMonth: "*", month: "*", dayOfWeek: "?" }), null);
  assert.equal(N.whenOf({ minute: "0", hour: "1", dayOfMonth: "1", month: "6", dayOfWeek: "?" }), null);
});
