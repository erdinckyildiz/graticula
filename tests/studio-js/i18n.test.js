// The pages' words in the reader's language — ADR-349. node --test tests/studio-js/i18n.test.js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");

const wwwroot = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
require(path.join(wwwroot, "i18n.js"));
const I = globalThis.GraticulaI18n;

const words = I._compile({
  "Save": "Kaydet",
  "Nothing in {0} yet.": "{0} içinde henüz bir şey yok.",
  "{0} item{1} selected": "{0} {0#Element|Elemente} ausgewählt",
  "Removes its {0} membership{1} and {2} share{3}.": "{0} üyeliğini ve {2} paylaşımını kaldırır.",
  "{0} of {1}": "{1} içinden {0}",
});

test("a key with no word of its own does not take a word apart (ux review 16: \"her\" read \"saer\")", () => {
  const w = I._compile({ "{0} h{1}": "{0} sa{1}", "{0} h": "{0} sa" });
  assert.equal(I._match(w, "Haritadaki her katmanı çizer", null), null);
  assert.equal(I._match(w, "Bu servisin gösterecek haritası yok.", null), null);
  assert.equal(I._match(w, "3 h 20 min", null), "3 sa 20 min");
  assert.equal(I._match(w, "3 h", null), "3 sa");
});

test("a Turkish word left in a translated sentence is not taken for English, and English still is (ux review 17)", () => {
  const tr = JSON.parse(fs.readFileSync(path.join(wwwroot, "locales", "tr.json"), "utf8"));
  const own = I._wordsOf(tr);
  const held = { text: "To delete it, unpublish its \uE0000\uE001 ve 1 grup first.", kept: ["3 katman"] };
  assert.equal(I._keptWhole("Silmek için önce \uE0000\uE001 ve 1 grup yayımını kaldırın.", held, own), true);
  // Without the language's words, "grup" reads as English and the sentence is refused: the fault this mends.
  assert.equal(I._keptWhole("Silmek için önce \uE0000\uE001 ve 1 grup yayımını kaldırın.", held, null), false);
  // A fragment that kept an English word of its source is still refused (round 16: "Aç: it in Map Viewer").
  assert.equal(I._keptWhole("Aç: it in Map Viewer.", { text: "Open it in Map Viewer.", kept: [] }, own), false);
  assert.equal(I._keptWhole("Silmek için önce delete", { text: "To delete it", kept: [] }, own), false);
  // A mark lost is refused whatever the words.
  assert.equal(I._keptWhole("Silmek için önce yayımını kaldırın.", held, own), false);
});

test("with the real Turkish words, every plural is translated and no Turkish word is taken apart (ux review 17)", () => {
  const tr = JSON.parse(fs.readFileSync(path.join(wwwroot, "locales", "tr.json"), "utf8"));
  const w = I._compile(tr);
  const rules = new Intl.PluralRules("tr");
  for (const [text, want] of [["5 items", "5 öğe"], ["Haritadaki her katmanı çizer", null], ["Bu servisin gösterecek haritası yok.", null], ["3 h 20 min", "3 sa 20 dk"]]) {
    const got = I._match(w, text, rules);
    if (want === null) assert.equal(got, null, text); else assert.ok(got && got.startsWith(want), `${text} -> ${got}`);
  }
  // Every key whose value is glued to a word of its own still matches its English plural, as the page writes it.
  const missed = [];
  for (const key of Object.keys(tr)) {
    if (!/[A-Za-z]\{\d+\}/.test(key) || !/[A-Za-z]{2}/.test(key.replace(/\{\d+\}/g, ""))) continue;
    const text = key.replace(/([A-Za-z])\{\d+\}/g, "$1s").replace(/\{\d+\}/g, "7");
    if (I._match(w, text, rules) === null) missed.push(key);
  }
  assert.deepEqual(missed, []);
});

test("an exact key is found as it is", () => {
  assert.equal(I._match(words, "Save", null), "Kaydet");
  assert.equal(I._match(words, "Save it", null), null);
});

test("a key with values matches what the page wrote and carries the values over, in the language's order", () => {
  assert.equal(I._match(words, "Nothing in Parcels 2024 yet.", null), "Parcels 2024 içinde henüz bir şey yok.");
  assert.equal(I._match(words, "3 of 10", null), "10 içinden 3");
});

test("a value glued to a word does not stop the match (membership{1} is memberships on the page)", () => {
  assert.equal(I._match(words, "Removes its 2 memberships and 1 share.", null), "2 üyeliğini ve 1 paylaşımını kaldırır.");
});

test("a plural choice follows the number, by the language's rules", () => {
  const de = new Intl.PluralRules("de");
  assert.equal(I._match(words, "1 item selected", de), "1 Element ausgewählt");
  assert.equal(I._match(words, "4 items selected", de), "4 Elemente ausgewählt");
  assert.equal(I._fill("{0#uno|varios}", ["1,000"], new Intl.PluralRules("es")), "varios");
});

test("English is the page as written: nothing is translated and t() fills the English", () => {
  assert.equal(I.lang, "en");
  assert.equal(I.translate("Save"), "Save");
  assert.equal(I.t("{0} of {1}", 3, 10), "3 of 10");
});

// The files a reader's browser loads: every language's words must keep every value its key has.
const locales = path.join(wwwroot, "locales");
// A value may be left out: many are English grammar ("s", "is"/"are", "a"/"an") with no place in another language,
// and `python tools/i18n.py dropped` lists them for review. A value the key does not have is always wrong.
for (const lang of ["tr", "de", "es", "hi", "ar"]) {
  test(`${lang}: no translation invents a value its key does not have, and none is empty`, { skip: !fs.existsSync(path.join(locales, `${lang}.json`)) }, () => {
    const all = JSON.parse(fs.readFileSync(path.join(locales, `${lang}.json`), "utf8"));
    const wrong = [];
    for (const [key, value] of Object.entries(all)) {
      const want = new Set([...key.matchAll(/\{(\d+)\}/g)].map(m => m[1]));
      const have = new Set([...value.matchAll(/\{(\d+)[#}]/g)].map(m => m[1]));
      for (const v of have) if (!want.has(v)) wrong.push(`${key} → ${value}: {${v}} is not in the key`);
      if (!value.trim()) wrong.push(`${key}: empty`);
    }
    assert.deepEqual(wrong.slice(0, 20), []);
  });
}

test("a language with more than two plural forms names them (Arabic has six)", () => {
  const ar = new Intl.PluralRules("ar");
  const t = "{0#zero=لا عناصر|one=عنصر واحد|two=عنصران|few={0} عناصر|many={0} عنصرًا|other={0} عنصر}";
  assert.equal(I._fill(t, ["0"], ar), "لا عناصر");
  assert.equal(I._fill(t, ["2"], ar), "عنصران");
  assert.equal(I._fill(t, ["5"], ar), "5 عناصر");
  assert.equal(I._fill(t, ["11"], ar), "11 عنصرًا");
});

// A right-to-left page is turned by logical properties: one physical margin or alignment and Arabic is drawn askew.
// tools/logical-css.py rewrites them; this keeps them from coming back.
test("our style sheets say start and end, not left and right", () => {
  const found = [];
  const sheets = [];
  const walk = dir => {
    for (const name of fs.readdirSync(dir)) {
      const full = path.join(dir, name);
      if (fs.statSync(full).isDirectory()) { if (!["locales", "symbols", "vendor"].includes(name)) walk(full); continue; } // vendor: third-party sheets, as packaged (ADR-366)
      if (name === "ol.css") continue;
      if (name.endsWith(".css")) sheets.push([full, fs.readFileSync(full, "utf8")]);
      else if (name.endsWith(".html")) {
        const html = fs.readFileSync(full, "utf8");
        for (const m of html.matchAll(/<style[^>]*>([\s\S]*?)<\/style>/g)) sheets.push([full, m[1]]);
      }
    }
  };
  walk(wwwroot);
  for (const [file, text] of sheets) {
    const code = text.replace(/\/\*[\s\S]*?\*\//g, "");
    for (const m of code.matchAll(/(?<![\w-])(?:(?:margin|padding)-(?:left|right)|border-(?:left|right)(?:-width|-color|-style)?|text-align\s*:\s*(?:left|right)\b|float\s*:\s*(?:left|right)\b)\s*:?/g)) {
      found.push(`${path.relative(wwwroot, file)}: ${m[0]}`);
    }
    // margin: top right bottom left with right ≠ left keeps a side in Arabic as surely as margin-left does.
    for (const m of code.matchAll(/(?<![\w-])(?:margin|padding)\s*:\s*([^;}(]+)[;}]/g)) {
      const parts = m[1].replace("!important", "").trim().split(/\s+/);
      if (parts.length === 4 && parts[1] !== parts[3]) found.push(`${path.relative(wwwroot, file)}: ${m[0]}`);
    }
  }
  assert.deepEqual(found.slice(0, 10), []);
});

// The page's words are translated where they stand, so code that reads them back and compares them with English
// works only in English: scene.js put "N placed." over its own failure, and five others did the same (2026-12-13).
// Code keeps what it means beside the words — a flag, a data attribute — and never asks the words.
test("no script compares the shown text with English", () => {
  const found = [];
  const walk = dir => {
    for (const name of fs.readdirSync(dir)) {
      const full = path.join(dir, name);
      if (fs.statSync(full).isDirectory()) { if (!["locales", "symbols"].includes(name)) walk(full); continue; }
      if (!name.endsWith(".js") || name === "i18n.js" || name.endsWith(".min.js")) continue;
      const text = fs.readFileSync(full, "utf8");
      const read = /(?:textContent|innerText)(?:\s*(?:===|!==|==|!=)\s*|\??\.(?:startsWith|endsWith|includes)\(\s*)(["'`])[A-Z][a-z]/g;
      for (const m of text.matchAll(read)) found.push(`${path.relative(wwwroot, full)}: ${m[0]}`);
    }
  };
  walk(wwwroot);
  assert.deepEqual(found, []);
});

// "The organization used 1,200 tokens this month" put "this month" into the Turkish sentence in English.
test("a lower-case value that is one of the page's words is translated; a capitalised one is a name and is not", () => {
  const w = I._compile({ "The organization used {0} tokens {1}.": "Kuruluş {1} {0} token kullandı.", "this month": "bu ay", "Content": "İçerik" });
  assert.equal(I._match(w, "The organization used 5 tokens this month."), "Kuruluş bu ay 5 token kullandı.");
  assert.equal(I._match(w, "The organization used 5 tokens Content."), "Kuruluş Content 5 token kullandı.");
});

test("a count inside a sentence is translated by its own words", () => {
  const w = I._compile({ "On in {0}: {1}.": "{0} içinde açık: {1}.", "{0} places": "{0} yer" });
  assert.equal(I._match(w, "On in 6 places: Studio."), "6 yer içinde açık: Studio.");
});

test("a sentence of ours added as a value is translated; a one-word capitalised value is not", () => {
  const w = I._compile({ "{0} layer from {1}.{2}": "{1} kaynağından {0} katman.{2}", "Not saved yet.": "Henüz kaydedilmedi." });
  assert.equal(I._match(w, "1 layer from hosted/x. Not saved yet."), "hosted/x kaynağından 1 katman. Henüz kaydedilmedi.");
});

test("the number style is the reader's choice apart from the language, and English with no choice is the browser's", () => {
  assert.equal(I._numberLocale("comma", "tr"), "en-US");
  assert.equal(I._numberLocale("dot", "en"), "de-DE");
  assert.equal(I._numberLocale("space", "ar"), "fr-FR");
  assert.equal(I._numberLocale("auto", "de"), "de");
  assert.equal(I._numberLocale("auto", "ar"), "ar-u-nu-latn");
  assert.equal(I._numberLocale("auto", "en"), null);
  assert.equal((1234.5).toLocaleString(I._numberLocale("dot", "en")), "1.234,5");
  assert.equal((1234.5).toLocaleString(I._numberLocale("comma", "de")), "1,234.5");
});

test("a plural is chosen for the number as written, grouping marks and all", () => {
  // Node writes 1.5 with a point, so the point is the decimal mark here and a comma groups.
  assert.equal(I._readNumber("1,000"), 1000);
  assert.equal(I._readNumber("1.5"), 1.5);
  assert.equal(I._readNumber("−3"), -3);
  assert.equal(I._fill("{0} {0#Element|Elemente}", ["1,000"]), "1,000 Elemente");
});

// "read and edit" has no digit in it: it is no number, not zero, and must not choose Arabic's "no items" form (2026-12-27).
test("a value without a digit takes the other form, not zero", () => {
  const t = "{0#zero=none|one=one|other={0} tools}";
  assert.equal(I._fill(t, ["read and edit"], new Intl.PluralRules("ar")), "read and edit tools");
  assert.equal(I._fill(t, ["0"], new Intl.PluralRules("ar")), "none");
});

test("a plural's ending does not take the rest of a sentence, nor its number the start of one (ux review 2026-12-27)", () => {
  const w = I._compile({ "{0} service{1}": "{0} servis", "{0} field{1} of this layer.": "bu katmanın {0} alanı." });
  assert.equal(I._match(w, "A service or layer named 'x' already exists. Choose another name.", null), null);
  assert.equal(I._match(w, "'bogus' is not a field of this layer.", null), null);
  assert.equal(I._match(w, "6 services", null), "6 servis");
  assert.equal(I._match(w, "1 field of this layer.", null), "bu katmanın 1 alanı.");
});

test("a name the page has marked as a person's is not read as our word inside a sentence (ADR-349 condition 3)", () => {
  const w = I._compile({ "Select {0}": "{0} seç", "roads": "yollar", "this month": "bu ay" });
  assert.equal(I._match(w, "Select roads", null), "yollar seç");
  I._names["roads"] = true;
  try {
    assert.equal(I._match(w, "Select roads", null), "roads seç");
    assert.equal(I._match(w, "Select this month", null), "bu ay seç");
  } finally { delete I._names["roads"]; }
});

test("a short pattern takes a name or a count, not an English sentence (ADR-349 condition 4)", () => {
  const w = I._compile({ "Share {0}": "{0} paylaş", "Not saved: {0}": "Kaydedilmedi: {0}" });
  assert.equal(I._match(w, "Share an item with anybody at all that is on the server", null), null);
  assert.equal(I._match(w, "Share roads", null), "roads paylaş");
  // After a colon any text may stand: the sentence was written to hold it.
  assert.equal(I._match(w, "Not saved: the name is in use by another layer", null), "Kaydedilmedi: the name is in use by another layer");
});

test("a name the page has marked is taken whole, before a pattern that would cut a word off it (ADR-349 condition 4)", () => {
  const w = I._compile({ "Show {0}": "{0} göster", "{0} layer": "{0} katmanı" });
  I._names["Canary map layer"] = true;
  try { assert.equal(I._match(w, "Show Canary map layer", null), "Canary map layer göster"); }
  finally { delete I._names["Canary map layer"]; }
});
