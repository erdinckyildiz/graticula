// A form's attachment element in the editing card (D-477): which files answer it, what its input type takes, its
// fewest and most files, and a new file's name — from the web map specification's formAttachmentElement and its input
// types (developers.arcgis.com/web-map-specification/objects/formAttachmentElement/, formImageInput/ …).
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const W = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const FA = require(path.join(W, "form-attachments.js"));
const FI = require(path.join(W, "form-info.js"));

test("the files that answer an element are those with its keyword, or every file without one", () => {
  const infos = [
    { id: 1, name: "a.jpg", keywords: "photos" },
    { id: 2, name: "b.pdf", keywords: "Permit, photos" },
    { id: 3, name: "c.jpg", keywords: "" },
  ];
  assert.deepEqual(FA.answering({ attachmentKeyword: "photos" }, infos).map(a => a.id), [1, 2]);
  assert.deepEqual(FA.answering({ attachmentKeyword: "PERMIT" }, infos).map(a => a.id), [2]);
  assert.deepEqual(FA.answering({}, infos).map(a => a.id), [1, 2, 3]);
  assert.deepEqual(FA.answering({ attachmentKeyword: "none" }, infos), []);
});

test("the input type sets what the picker offers and whether it asks the camera; a signature is not drawn", () => {
  assert.deepEqual(FA.inputOf({ inputType: { type: "image", inputMethod: "capture" } }), { accept: "image/*", capture: true, signature: false, kinds: ["image"] });
  assert.equal(FA.inputOf({ inputType: { type: "image", inputMethod: "any" } }).capture, false);
  assert.equal(FA.inputOf({ inputType: { type: "attachment", inputTypes: [{ type: "image" }, { type: "video" }] } }).accept, "image/*,video/*");
  assert.equal(FA.inputOf({ inputType: { type: "attachment", inputTypes: [{ type: "image" }, { type: "document" }] } }).accept, "");
  assert.equal(FA.inputOf({ inputType: { type: "attachment", inputMethod: "any" } }).accept, "");
  assert.equal(FA.inputOf({}).accept, "");
  assert.equal(FA.inputOf({ inputType: { type: "signature" } }).signature, true);
  assert.equal(FA.inputOf({ inputType: { type: "audio" } }).accept, "audio/*");
});

test("the most files stops adding, the fewest refuses the save", () => {
  assert.equal(FA.canAdd({ maxAttachmentCount: 2 }, 1).ok, true);
  assert.deepEqual(FA.canAdd({ maxAttachmentCount: 2 }, 2), { ok: false, said: "This takes up to 2 files." });
  assert.equal(FA.canAdd({}, 50).ok, true);
  assert.equal(FA.tooFew({ minAttachmentCount: 1, label: "Site photo" }, 0), "Add at least 1 file.");
  assert.equal(FA.tooFew({ minAttachmentCount: 1, inputType: { type: "image" } }, 0), "Add at least 1 photo.");
  assert.equal(FA.canAdd({ maxAttachmentCount: 1 }, 1).said, "This takes up to 1 file.");
  assert.equal(FA.tooFew({ minAttachmentCount: 3 }, 1), "Add at least 3 files.");
  assert.equal(FA.tooFew({ minAttachmentCount: 1 }, 1), "");
  assert.equal(FA.tooFew({}, 0), "");
});

test("a new file keeps its name unless the element says not, when it is named after the keyword and the time", () => {
  const at = new Date(2026, 11, 10, 9, 5, 7);
  assert.equal(FA.fileName({}, "IMG_1.jpg", at), "IMG_1.jpg");
  assert.equal(FA.fileName({ useOriginalFilename: true }, "IMG_1.jpg", at), "IMG_1.jpg");
  assert.equal(FA.fileName({ useOriginalFilename: false, attachmentKeyword: "site photo" }, "IMG_1.JPG", at), "site_photo-20261210-090507.JPG");
  assert.equal(FA.fileName({ useOriginalFilename: false }, "scan", at), "attachment-20261210-090507");
  assert.equal(FA.sizeText(512), "512 B");
  assert.equal(FA.sizeText(2048), "2.0 KB");
  assert.equal(FA.sizeText(3 * 1024 * 1024), "3.0 MB");
});

test("an attachment element's editableExpression is evaluated, and it is editable without one", () => {
  const form = {
    formElements: [
      { type: "field", fieldName: "status" },
      { type: "attachment", label: "Photos", attachmentKeyword: "photos", editableExpression: "open" },
      { type: "attachment", label: "Other", attachmentKeyword: "other" },
    ],
    expressionInfos: [{ name: "open", expression: "$feature.status == 'open'", returnType: "boolean" }],
  };
  const fields = [{ name: "status", type: "esriFieldTypeString", editable: true, nullable: true }];
  const evaluate = status => FI.evaluate(form, { fields, values: { status }, zone: "UTC" }).elements.filter(e => e.type === "attachment");
  assert.deepEqual(evaluate("open").map(e => e.editable), [true, true]);
  assert.deepEqual(evaluate("closed").map(e => e.editable), [false, true]);
});
