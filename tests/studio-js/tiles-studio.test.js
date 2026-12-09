// D-546, ADR-278 condition 1: what a 3D Tiles archive's item page and the scene viewer say when the archive's tiles are
// glTF 1.0 — the notice and its steps for whoever manages the item, the owner named to anyone else, the address row,
// and the scene viewer's one clause, row note and Properties notice (UX review 2026-12-10).
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const www = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const T = require(path.join(www, "tiles-studio.js"));
const S = require(path.join(www, "scene-tiles.js"));

const id = "2bf047a2cb624e578df058e148b467fe";
const warned = { id, kind: "3tz", contentWarning: "Its tiles hold glTF 1.0.", manages: true, owner: "ci", fileName: "gltf-one.3tz" };

test("an archive whose tiles will draw, or another kind of item, has no notice", () => {
  assert.equal(T.tzNoticeHtml({ ...warned, contentWarning: null }), "");
  assert.equal(T.tzNoticeHtml({ ...warned, kind: "slpk" }), "");
  assert.equal(T.tzNoticeHtml(null), "");
});

test("whoever manages it reads the lead, the three commands with Copy, and Replace file", () => {
  const html = T.tzNoticeHtml(warned);
  assert.match(html, /class="factornotice tz-notice" role="note" id="docTilesWarning"/);
  assert.match(html, /<b id="docTilesWarningLead">This layer will not draw in a scene\.<\/b>/);
  assert.match(html, /Upgrade the archive to 3D Tiles 1\.1 with the free 3d-tiles-tools, then replace this file\./);
  assert.deepEqual(T.tzCommands(warned), [
    "npx 3d-tiles-tools convert -i gltf-one.3tz -o unpacked",
    "npx 3d-tiles-tools upgrade -i unpacked/tileset.json -o upgraded --targetVersion 1.1",
    "npx 3d-tiles-tools convert -i upgraded -o upgraded.3tz",
  ]);
  assert.equal((html.match(/<li><code>/g) || []).length, 3);
  assert.equal((html.match(/data-copy="npx 3d-tiles-tools/g) || []).length, 3);
  assert.match(html, /<button type="button" class="primary" data-tz-replace[^>]*>Replace file<\/button>/);
  assert.doesNotMatch(html, /Ask the owner/);
});

test("a file name a command cannot carry unquoted is replaced by a stand-in", () => {
  assert.equal(T.tzCommands({ ...warned, fileName: "my tiles; rm.3tz" })[0], "npx 3d-tiles-tools convert -i archive.3tz -o unpacked");
});

test("a reader who does not manage it is told to ask the owner, and gets no steps", () => {
  const html = T.tzNoticeHtml({ ...warned, manages: false, owner: "ayşe" });
  assert.match(html, /Ask the owner, ayşe, to upgrade it\./);
  assert.doesNotMatch(html, /<ol|data-tz-replace|npx/);
});

test("a hosted 3D layer's address row has Copy; another item has none", () => {
  assert.equal(T.tzServiceUrl(warned, "https://h"), `https://h/rest/services/hosted/${id}/3DTilesServer/tileset.json`);
  assert.equal(T.tzServiceUrl({ id, kind: "slpk" }, "https://h"), `https://h/rest/services/hosted/${id}/SceneServer`);
  assert.equal(T.tzServiceUrl({ id, kind: "pdf" }, "https://h"), null);
  const row = T.tzUrlRow(warned, "https://h");
  assert.match(row, /<dt>URL<\/dt>/);
  assert.match(row, /data-copy="https:\/\/h\/rest\/services\/hosted\/[0-9a-f]{32}\/3DTilesServer\/tileset\.json"/);
  assert.equal(T.tzUrlRow({ id, kind: "pdf" }, "https://h"), "");
});

test("the scene viewer's status is one clause, its row note is described, and Properties links to the fix", () => {
  assert.equal(S.sctzStatus("Lyon"), "Lyon is added but will not draw: its tiles are glTF 1.0.");
  assert.equal(S.sctzStatus("Lyon", true), "Lyon is in this scene but will not draw: its tiles are glTF 1.0.");
  const row = S.sctzRowNote("abc");
  assert.equal(row.described, "sctz-abc");
  assert.match(row.hidden, /class="sr-only" id="sctz-abc">Its tiles are glTF 1\.0; open Properties for the fix\./);
  assert.doesNotMatch(row.note, /title=/);
  const notice = S.sctzNoticeHtml({ __contentWarning: "x", url: `https://h/rest/services/hosted/${id}/3DTilesServer/tileset.json` });
  assert.match(notice, /role="note"/);
  assert.match(notice, new RegExp(`href="/studio/#/item/${id}"`));
  assert.equal(S.sctzNoticeHtml({ url: "x" }), "");
});
