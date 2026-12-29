// The organization's banner and access notices, and the project's announcements (ADR-382): the parts with no page in them.
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const wwwroot = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const N = require(path.join(wwwroot, "org-notices-draw.js"));
const S = require(path.join(wwwroot, "notices-settings.js"));
const A = require(path.join(wwwroot, "announcements.js"));

test("an address in the text is followed without the full stop after it, and nothing else is a link", () => {
  assert.deepEqual(N.pieces("Read https://a.example/terms. Then javascript:alert(1)"),
    [{ text: "Read " }, { text: "https://a.example/terms", url: "https://a.example/terms" }, { text: ". Then javascript:alert(1)" }]);
  assert.deepEqual(N.pieces("(see https://a.example/x)").map(p => p.url), [undefined, "https://a.example/x", undefined]);
  assert.deepEqual(N.pieces("<b>no</b>"), [{ text: "<b>no</b>" }]);
});

test("a notice is due until there is an answer, and again when its words change", () => {
  const set = { anonymous: { title: "T", text: "x", buttons: "okOnly" }, members: null };
  assert.equal(N.due(set, "anonymous", []), set.anonymous);
  const answered = [N.mark("anonymous", set.anonymous)];
  assert.equal(N.due(set, "anonymous", answered), null);
  assert.equal(N.due(set, "members", []), null);
  assert.ok(N.due({ anonymous: { ...set.anonymous, text: "y" } }, "anonymous", answered));
  // A member's answer is that member's: whoever signs in after them in the same browser is asked.
  const members = { members: set.anonymous }, ayse = [N.mark("members", set.anonymous, "ayse")];
  assert.equal(N.due(members, "members", ayse, "ayse"), null);
  assert.ok(N.due(members, "members", ayse, "john"));
});

test("what is turned on needs its words, and what is off does not", () => {
  const off = { enabled: false, title: "", text: "" };
  assert.deepEqual(S.ntMissing({ banner: off, anonymous: off, members: off }), []);
  assert.deepEqual(S.ntMissing({ banner: { enabled: true, text: "" }, anonymous: { ...off, enabled: true, title: "T" }, members: off }).map(m => m.field), ["ntBannerText", "ntAnonText"]);
  assert.equal(Math.round(S.ntContrast(S.ntRgb("#000000"), S.ntRgb("#ffffff"))), 21);
});

test("announcements: the critical one first, a dismissed one not, in the reader's language where it has it", () => {
  const list = [{ announcementId: "a", severity: "information", publicationDate: 9 }, { announcementId: "b", severity: "critical", publicationDate: 1 }, { announcementId: "c", severity: "critical", publicationDate: 5, dismissed: true }];
  assert.deepEqual(A.anWaiting(list).map(a => a.announcementId), ["b", "a"]);
  const one = { title: "Update", description: "Now", linkUrl: "https://graticula.com/", translations: { tr: { title: "Güncelleyin" } } };
  assert.deepEqual(A.anWords(one, "tr"), { title: "Güncelleyin", description: "Now", linkText: "https://graticula.com/", language: "tr" });
  assert.equal(A.anWords(one, "de").title, "Update");
});
