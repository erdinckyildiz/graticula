// The pop-up text element's rich-text editor (D-619): what the surface writes into the element's `text`, and which
// addresses may become links. Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const W = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const PE = require(path.join(W, "popup-elements.js"));
const R = require(path.join(W, "webmap-popup-rich.js"));

test("what the surface holds is written through the sanitizer", () => {
  assert.equal(R.wmrtText("<b>Name:</b> {NAME}", PE.sanitize), "<b>Name:</b> {NAME}");
  // A browser's own markup that the pop-up would not draw is gone before it is written.
  assert.equal(R.wmrtText('<span style="color:red" onclick="x()">red</span>', PE.sanitize), "<span>red</span>");
  assert.equal(R.wmrtText("<script>alert(1)</script>ok", PE.sanitize), "ok");
  assert.equal(R.wmrtText('<a href="javascript:alert(1)">x</a>', PE.sanitize), "<a>x</a>");
});

test("an emptied editor writes nothing, not the paragraph a browser leaves", () => {
  for (const left of ["", "<br>", "<div><br></div>", "<p><br></p>", " &nbsp; ", "<div></div><br>"]) {
    assert.equal(R.wmrtText(left, PE.sanitize), "", JSON.stringify(left));
  }
  assert.equal(R.wmrtText("<div>{NAME}</div>", PE.sanitize), "<div>{NAME}</div>");
});

test("a link is offered for web and mail addresses only, the sanitizer's own rule", () => {
  assert.ok(R.wmrtLinkable("https://example.com/a?b=1"));
  assert.ok(R.wmrtLinkable("http://example.com"));
  assert.ok(R.wmrtLinkable("mailto:someone@example.com"));
  assert.ok(!R.wmrtLinkable("javascript:alert(1)"));
  assert.ok(!R.wmrtLinkable("example.com"));
  assert.ok(!R.wmrtLinkable("https://"));
  assert.ok(!R.wmrtLinkable(""));
});

test("the markup draws the stored text sanitized, with a toolbar and the HTML view hidden", () => {
  const html = R.wmrtMarkup("pd-1-0-text", "Text", '<b>x</b><img src="javascript:1">', "<textarea id=\"pd-1-0-text\"></textarea>", "hint", PE.sanitize);
  assert.match(html, /role="toolbar"/);
  assert.match(html, /contenteditable="true"/);
  assert.match(html, /<b>x<\/b>/);
  assert.doesNotMatch(html, /javascript/);
  assert.match(html, /class="pd-rtehtml" hidden/);
  for (const [cmd] of R.WMRT_COMMANDS) assert.match(html, new RegExp(`data-wmrt-cmd="${cmd}"`));
});
