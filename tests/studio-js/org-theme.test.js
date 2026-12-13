// Organization › Settings › Theme (ADR-350): the checks the page makes before Save, which must agree with the server's
// (OrganizationTheme.cs), and what Save sends.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const T = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "org-theme.js"));

test("contrast is WCAG's ratio", () => {
  assert.equal(T.otContrast("#000000", "#ffffff").toFixed(0), "21");
  assert.equal(T.otContrast("#ffffff", "#ffffff"), 1);
  // Graticula's own blue on white, as the stylesheet records it.
  assert.ok(Math.abs(T.otContrast("#1565d8", "#ffffff") - 5.4) < 0.2);
});

test("the text on the bar is white on a dark bar and ink on a light one, as the server chooses", () => {
  assert.equal(T.otInkOn("#172924"), "#ffffff");
  assert.equal(T.otInkOn("#ffffff"), "#101826");
  assert.equal(T.otInkOn("#e8eef4"), "#101826");
});

test("a buttons' colour white text cannot be read on is a sentence, and one it can is none", () => {
  assert.match(T.otActionProblem("#7fd0ff"), /1\.7:1 against white/);
  assert.match(T.otActionProblem("#ffcc00"), /4\.5:1/);
  assert.equal(T.otActionProblem("#1565d8"), "");
  assert.equal(T.otActionProblem("#0f6d5f"), "");
  assert.equal(T.otActionProblem("blue"), "Choose a colour.");
});

test("a draft is a change when its theme, its custom colours or its logo differ", () => {
  const saved = { palette: "graticula", header: "#ffffff", action: "#1565d8", logo: "" };
  assert.equal(T.otDirty(saved, { ...saved, logo: "", removeLogo: false }), false);
  assert.equal(T.otDirty(saved, { ...saved, palette: "forest" }), true);
  assert.equal(T.otDirty({ ...saved, palette: "custom" }, { ...saved, palette: "custom", header: "#000000" }), true);
  assert.equal(T.otDirty(saved, { ...saved, logo: "data:image/png;base64,AA==" }), true);
  assert.equal(T.otDirty(saved, { ...saved, removeLogo: true }), true);
});

test("Save sends colours only for a custom theme, and the logo only when it changes", () => {
  assert.deepEqual(T.otRequest({ palette: "navy", header: "#000000", action: "#000000", logo: "", removeLogo: false }), { palette: "navy" });
  assert.deepEqual(T.otRequest({ palette: "custom", header: "#aa3300", action: "#1f4e79", logo: "", removeLogo: false }),
    { palette: "custom", header: "#aa3300", action: "#1f4e79" });
  assert.deepEqual(T.otRequest({ palette: "graticula", logo: "data:x", removeLogo: false }), { palette: "graticula", logo: "data:x" });
  assert.deepEqual(T.otRequest({ palette: "graticula", logo: "", removeLogo: true }), { palette: "graticula", removeLogo: true });
});
