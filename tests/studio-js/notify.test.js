"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const { sentence, KINDS } = require("../../src/Graticula.Host/wwwroot/notify-words.js");
const { nfRequest, nfBadge } = require("../../src/Graticula.Host/wwwroot/mail-settings.js");

// ADR-400: what a notification says, and what the mail card sends.
const say = (s, ...a) => s.replace(/\{(\d+)\}/g, (m, i) => a[i] ?? m).replace(/[\u2068\u2069]/g, "");

test("every kind says what happened, and a counted one how often", () => {
  assert.equal(sentence({ kind: "task", count: 1, data: { step: "Look", job: "#3 Hydrant" } }, say), "Look waits for you in #3 Hydrant");
  assert.equal(sentence({ kind: "records", count: 1, data: {} }, say), "A new record");
  assert.equal(sentence({ kind: "records", count: 1200, data: {} }, say, n => `${n / 1000}k`), "1.2k new records");
  assert.equal(sentence({ kind: "comment", count: 2, data: { who: "Ada" } }, say), "2 new comments, the latest from Ada");
  assert.equal(sentence({ kind: "alert", count: 1, data: { alert: "Too fast", track: "T-9" } }, say), "Too fast: alert for T-9");
  for (const kind of Object.keys(KINDS)) assert.ok(sentence({ kind, count: 2, data: {} }, say).length > 3, kind);
});

const form = { enabled: true, host: " smtp.example.com ", port: "587", security: "starttls", user: "u", password: "", from: "a@b.c", fromName: "", address: "https://m.example.com", reset: true };

test("a kept password is not touched unless it is typed, and goes with its user name", () => {
  assert.equal("password" in nfRequest(form), false);
  assert.equal(nfRequest({ ...form, password: "x y" }).password, "x y");
  assert.equal(nfRequest({ ...form, user: " " }).password, "");
  assert.deepEqual([nfRequest(form).host, nfRequest(form).port], ["smtp.example.com", 587]);
});

test("the bell counts to 99", () => assert.deepEqual([0, 7, 99, 100].map(nfBadge), ["", "7", "99", "99+"]));
