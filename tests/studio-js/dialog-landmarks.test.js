// D-532: a dialog's header and footer are not page landmarks. A <header> or <footer> outside sectioning content maps to
// banner and contentinfo (HTML-AAM, https://www.w3.org/TR/html-aam-1.0/#el-header and #el-footer), and a <dialog> is not
// sectioning content, so every open dialog added a second banner and contentinfo — measured in Chrome's accessibility
// tree on the item Share dialog, 2026-12-10. Each dialog's head and foot carry role="none"; this keeps a new one honest.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");

const W = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const pages = fs.readdirSync(W).filter(f => /\.(html|js)$/.test(f));

test("every dialog head and foot in Studio's markup gives up the landmark role", () => {
  const bare = [];
  let seen = 0;
  for (const file of pages) {
    const text = fs.readFileSync(path.join(W, file), "utf8");
    for (const m of text.matchAll(/<(header|footer)\b[^>]*class="(?:dialoghead|dialogfoot)\b[^"]*"[^>]*>/g)) {
      seen++;
      if (!/\brole="none"/.test(m[0])) bare.push(`${file}: ${m[0].slice(0, 80)}`);
    }
  }
  assert.ok(seen > 70, `the dialogs were found (${seen})`);
  assert.deepEqual(bare, []);
});

test("an item's Share dialog has a width rather than shrinking to its longest line", () => {
  const css = fs.readFileSync(path.join(W, "console.css"), "utf8");
  // One gutter in both rules, and no padding, so the footer runs to the dialog's edges (UX review 2026-12-10, S1, S2).
  assert.match(css, /#docShare, #mapShare \{ width: min\(560px, calc\(100vw - 32px\)\); max-width: calc\(100vw - 32px\); padding: 0; \}/);
});
