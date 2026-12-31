/*
  The form designer — ADR-287 §5.8, built 2026-11-09 by owner decision ("Survey123 web tasarımcısı", "Şimdi, aynı dalda").

  <b>Survey123's web designer, in its structure.</b> The form in the middle as it reads, a question at a time; a panel at
  the side with Add (the question types), Edit (the chosen question), Settings (the form's own) and Preview (the form
  as the phone draws it). Save writes; nothing is written before.

  <b>One model, and the designer edits it in place.</b> The stored form is the XLSForm's sheets as rows and columns
  (FormModel on the server). The designer reads those rows, changes the cells it knows — type, name, label, hint,
  required, relevant, constraint, default, appearance, read only, calculation, parameters, repeat_count — and leaves
  every other cell where it was. A column it does not edit is listed on screen and travels with the XLSForm untouched.
  There is no second model behind the designer to fall out of step with the workbook.

  <b>The server decides.</b> Every change is checked as it is made, through the same /check the upload uses; what it
  refuses is listed with its row and column, and Save is refused by the server for the same reasons — the designer
  never holds a rule of its own that could disagree.

  <b>Every name here starts with fd</b>, because classic scripts share one namespace (console.js defines the rest).
*/
"use strict";

/** The open designer: the form's id, its item, the model being edited, and what is chosen and shown. */
let fdState = null;

/** Unsaved models by form id, kept while this tab is open, so leaving the page and coming back loses nothing. */
const fdKept = new Map();

/** A stable key per survey row, so a redraw can find the card that had focus. Rows are arrays, kept by identity. */
const fdKeys = new WeakMap();
let fdKeySeq = 0;
const fdKey = row => { if (!fdKeys.has(row)) fdKeys.set(row, `r${++fdKeySeq}`); return fdKeys.get(row); };

/** Rows whose name the designer made from the label, and keeps making until somebody types a name. */
const fdAutoNames = new WeakSet();

/**
 * What an Email and a Website question accept (ADR-362 §5.6): a text question with a rule, as XLSForm has no type for
 * either. The rule is the type's mark — the designer knows the question by it — and the fill page reads it to offer the
 * keyboard for an address and to say, in the reader's language, what it wants: the designer writes no message, which
 * would be saved in the author's English (review 33). Loose on purpose: one @ with a dot after it; a name with a dot,
 * its http:// or https:// optional, as people type www.example.com.
 */
const FD_EMAIL_RULE = "regex(., '^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$')";
const FD_URL_RULE = "regex(., '^(https?://)?[^\\s/.]+\\.[^\\s]+$')";

/** A sentence in the reader's language, for one the designer builds itself (Studio's translation, ADR-349). */
const fdT = (key, ...values) => typeof GraticulaI18n !== "undefined" && GraticulaI18n.t ? GraticulaI18n.t(key, ...values)
  : String(key).replace(/\{(\d+)\}/g, (m, i) => values[Number(i)] ?? m);

/** The types offered under Add, in Survey123's order, each as the cells it writes. */
const FD_TYPES = [
  { key: "text", word: "Single line text", type: "text", shelf: "Text", family: "value" },
  { key: "multiline", word: "Multiline text", type: "text", appearance: "multiline", shelf: "Text", family: "value" },
  { key: "email", word: "Email", type: "text", constraint: FD_EMAIL_RULE, accepts: "Accepts an email address, such as name@example.com.",
    shelf: "Text", family: "value" },
  { key: "website", word: "Website", type: "text", constraint: FD_URL_RULE, accepts: "Accepts a web address, such as example.com.",
    shelf: "Text", family: "value" },
  { key: "barcode", word: "Barcode", type: "barcode", shelf: "Text" },
  { key: "note", word: "Note", type: "note", shelf: "Text" },
  { key: "select_one", word: "Single choice", type: "select_one", choices: true, shelf: "Choice", family: "choice" },
  { key: "select_multiple", word: "Multiple choice", type: "select_multiple", choices: true, shelf: "Choice", family: "choice" },
  { key: "dropdown", word: "Dropdown", type: "select_one", appearance: "minimal", choices: true, shelf: "Choice", family: "choice" },
  { key: "likert", word: "Likert", type: "select_one", appearance: "likert", choices: true, shelf: "Choice", family: "choice" },
  // A grid is a table-list group of single-choice rows over one list: its columns (ADR-362 §5.7).
  { key: "grid", word: "Single choice grid", type: "begin group", appearance: "table-list", container: true, grid: true, shelf: "Choice" },
  // Ranking puts every choice of its list in order; the answer is the names in that order, joined by commas (ADR-362 §5.15).
  { key: "rank", word: "Ranking", type: "rank", choices: true, shelf: "Choice", family: "choice" },
  { key: "acknowledge", word: "Acknowledge", type: "acknowledge", shelf: "Choice" },
  { key: "integer", word: "Number", type: "integer", shelf: "Number and date", family: "value" },
  { key: "decimal", word: "Decimal number", type: "decimal", shelf: "Number and date", family: "value" },
  // Rating is stars and Slider a slider, as Survey123's are; Rating wrote a slider until 2026-12-18 (ADR-362 §5.6).
  { key: "slider", word: "Slider", type: "range", parameters: "start=0 end=10 step=1", shelf: "Number and date" },
  { key: "rating", word: "Rating", type: "range", appearance: "rating", parameters: "start=1 end=5 step=1", shelf: "Number and date" },
  { key: "date", word: "Date", type: "date", shelf: "Number and date", family: "value" },
  { key: "time", word: "Time", type: "time", shelf: "Number and date", family: "value" },
  { key: "dateTime", word: "Date and time", type: "dateTime", shelf: "Number and date", family: "value" },
  { key: "geopoint", word: "Map point", type: "geopoint", shelf: "Location and media", family: "place" },
  { key: "geotrace", word: "Map line", type: "geotrace", shelf: "Location and media", family: "place" },
  { key: "geoshape", word: "Map area", type: "geoshape", shelf: "Location and media", family: "place" },
  // Address is a text question whose answer is searched for with a locator: XLSForm's geocode appearance (ADR-362 §5.16).
  { key: "address", word: "Address", type: "text", appearance: "geocode", shelf: "Location and media", family: "value" },
  // Location list is two rows: a choice searching a layer's features, and right after it the hidden location question its
  // calculation fills with the chosen feature's shape (ADR-362 §5.17). Known by the pair (fdPairOf), not by a cell.
  { key: "locationlist", word: "Location list", type: "select_one", shelf: "Location and media", pair: true },
  { key: "image", word: "Image", type: "image", shelf: "Location and media", family: "media" },
  { key: "signature", word: "Signature", type: "image", appearance: "signature", shelf: "Location and media", family: "media" },
  { key: "draw", word: "Drawing", type: "image", appearance: "draw", shelf: "Location and media", family: "media" },
  { key: "annotate", word: "Photo to draw on", type: "image", appearance: "annotate", shelf: "Location and media", family: "media" },
  { key: "file", word: "File", type: "file", shelf: "Location and media", family: "media" },
  { key: "audio", word: "Audio", type: "audio", shelf: "Location and media", family: "media" },
  { key: "hidden", word: "Hidden", type: "hidden", shelf: "Behind the scenes" },
  { key: "calculate", word: "Calculation", type: "calculate", shelf: "Behind the scenes" },
  // A page is a group shown on a page of its own; adding one turns the form's pages on (ADR-362 §5.6).
  { key: "page", word: "Page", type: "begin group", appearance: "field-list", container: true, page: true, shelf: "Structure" },
  { key: "group", word: "Group", type: "begin group", container: true, shelf: "Structure" },
  { key: "repeat", word: "Repeat", type: "begin repeat", container: true, shelf: "Structure" },
];

/**
 * A glyph for each type under Add, as Survey123's buttons carry one (§5.9). Drawn here, from plain shapes: the
 * look is the convention — a calendar for a date, a pin for a point — and none is taken from anyone's set.
 */
const FD_GLYPHS = {
  text: '<path d="M4 7V5h16v2M12 5v14M9 19h6"/>',
  multiline: '<path d="M4 6h16M4 10h16M4 14h16M4 18h10"/>',
  email: '<rect x="3" y="5" width="18" height="14" rx="2"/><path d="m3 7 9 6 9-6"/>',
  website: '<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18"/>',
  barcode: '<path d="M4 5v14M7 5v14M10 5v14M14 5v14M16 5v14M20 5v14"/>',
  note: '<path d="M6 3h9l4 4v14H6z"/><path d="M15 3v4h4M9 12h7M9 16h5"/>',
  select_one: '<circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="4" fill="currentColor"/>',
  select_multiple: '<rect x="4" y="4" width="16" height="16" rx="3"/><path d="m8 12 3 3 5-6"/>',
  dropdown: '<rect x="3" y="6" width="18" height="12" rx="2"/><path d="m14 11 2 2 2-2"/>',
  likert: '<circle cx="5" cy="12" r="2.5"/><circle cx="12" cy="12" r="2.5" fill="currentColor"/><circle cx="19" cy="12" r="2.5"/><path d="M7.5 12h2M14.5 12h2"/>',
  grid: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M3 10h18M3 15h18M9 4v16"/>',
  rank: '<path d="M10 6h10M10 12h10M10 18h10M5 4v4M4 14h2.5l-2.5 3h2.5"/>',
  acknowledge: '<rect x="4" y="4" width="16" height="16" rx="3"/><path d="m8 12 3 3 5-6"/>',
  integer: '<path d="M5 9h2v8M10 9h4l-4 8h4M17 9h3l-2 3a2.5 2.5 0 1 1-1 4"/>',
  decimal: '<path d="M5 9h2v8"/><circle cx="10" cy="16.5" r=".8" fill="currentColor"/><path d="M13 9h4l-4 8h4"/>',
  slider: '<path d="M3 12h18"/><circle cx="9" cy="12" r="3"/>',
  rating: '<path d="m12 3 2.6 5.6 6.1.7-4.5 4.2 1.2 6L12 16.6 6.6 19.5l1.2-6-4.5-4.2 6.1-.7z"/>',
  date: '<rect x="3" y="5" width="18" height="16" rx="2"/><path d="M3 10h18M8 3v4M16 3v4"/>',
  time: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',
  dateTime: '<rect x="3" y="5" width="12" height="12" rx="2"/><path d="M3 9h12M7 3v3M11 3v3"/><circle cx="17" cy="17" r="4"/><path d="M17 15v2l1 1"/>',
  geopoint: '<path d="M12 21s-6-5.4-6-11a6 6 0 0 1 12 0c0 5.6-6 11-6 11z"/><circle cx="12" cy="10" r="2"/>',
  geotrace: '<circle cx="5" cy="18" r="2"/><circle cx="12" cy="8" r="2"/><circle cx="19" cy="15" r="2"/><path d="m6.3 16.4 4.4-6.8M13.7 9.3l3.8 4.3"/>',
  geoshape: '<path d="M5 8 12 4l7 5-2 10H7z"/>',
  address: '<path d="M3 11 12 4l9 7"/><path d="M5 10v10h14V10"/><path d="M10 20v-5h4v5"/>',
  locationlist: '<path d="M3 6h9M3 12h9M3 18h9"/><path d="M18 15s-3.5-3-3.5-6a3.5 3.5 0 0 1 7 0c0 3-3.5 6-3.5 6z"/><circle cx="18" cy="9" r="1"/>',
  image: '<rect x="3" y="5" width="18" height="14" rx="2"/><circle cx="9" cy="10" r="2"/><path d="m21 16-5-5-8 8"/>',
  signature: '<path d="M3 18c3-1 4-10 7-10s-1 9 2 9 3-5 5-5 2 3 4 3M3 21h18"/>',
  draw: '<path d="m4 20 4-1 10-10-3-3L5 16z"/><path d="m13 7 3 3"/>',
  annotate: '<rect x="3" y="5" width="14" height="12" rx="2"/><path d="m14 21 2-1 5-5-2-2-5 5z"/>',
  file: '<path d="m20 11-8 8a5 5 0 0 1-7-7l8-8a3.5 3.5 0 0 1 5 5l-8 8a2 2 0 0 1-3-3l7-7"/>',
  audio: '<rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3"/>',
  hidden: '<path d="M3 3l18 18M10.6 6.1A9.8 9.8 0 0 1 12 6c5 0 9 6 9 6a15 15 0 0 1-3 3.6M6.6 6.6C4.3 8.1 3 12 3 12s4 6 9 6a9 9 0 0 0 4-.9"/>',
  calculate: '<rect x="5" y="3" width="14" height="18" rx="2"/><path d="M8 7h8M8 12h2M14 12h2M8 16h2M14 16h2"/>',
  page: '<path d="M6 3h12v18H6z"/><path d="M9 8h6M9 12h6M9 16h3"/>',
  group: '<rect x="3" y="3" width="18" height="18" rx="2" stroke-dasharray="3 2"/><path d="M7 8h10M7 12h10"/>',
  repeat: '<path d="M17 2l3 3-3 3"/><path d="M4 11V9a4 4 0 0 1 4-4h12M7 22l-3-3 3-3"/><path d="M20 13v2a4 4 0 0 1-4 4H4"/>',
};
const fdGlyph = key => FD_GLYPHS[key] ? `<svg class="fdglyph" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"
  stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">${FD_GLYPHS[key]}</svg>` : "";

/** The Add list's headings, in order. */
const FD_SHELVES = ["Text", "Choice", "Number and date", "Location and media", "Behind the scenes", "Structure"];

/** The type a row is, as Add offered it: its base, and the appearance that names it when there is one. */
function fdSpecOf(row) {
  const { base } = fdType(row);
  if (base === "select_one" && fdPairOf(row)) return FD_TYPES.find(t => t.key === "locationlist");
  const rule = fdGet(fdSheet("survey"), row, "constraint").trim();
  const ruled = rule && FD_TYPES.find(t => t.type === base && t.constraint === rule);
  if (ruled) return ruled;
  const app = fdGet(fdSheet("survey"), row, "appearance").split(/\s+/);
  return FD_TYPES.find(t => t.type === base && t.appearance && app.includes(t.appearance))
    || FD_TYPES.find(t => t.type === base && !t.appearance) || null;
}

/** Changes a question to another type of its family, which stores its answer the same way (Survey123's type switch). */
function fdChangeType(row, spec) {
  const survey = fdSheet("survey");
  const was = fdSpecOf(row);
  const { list } = fdType(row);
  fdPut(survey, row, "type", spec.choices ? `${spec.type} ${list}` : spec.type);
  const kept = fdGet(survey, row, "appearance").split(/\s+/).filter(a => a && a !== was?.appearance);
  if (spec.appearance) kept.push(spec.appearance);
  fdPut(survey, row, "appearance", kept.join(" "));
  // An Email's or a Website's rule is its type: it goes with the type, and the new type's comes with it (review 33).
  if (was?.constraint && was.constraint !== spec.constraint) {
    fdPut(survey, row, "constraint", "");
    fdPut(survey, row, "constraint_message", "");
  }
  if (spec.constraint) fdPut(survey, row, "constraint", spec.constraint);
  // An Address's locator belongs to its search (ADR-362 §5.16); the server refuses geocode= on any other question.
  if (was?.key === "address" && spec.key !== "address") fdPut(survey, row, "bind::esri:parameters", fdWithLocator(fdGet(survey, row, "bind::esri:parameters"), ""));
}

/** A <c>bind::esri:parameters</c> cell with its <c>geocode=</c> replaced by the locator given, or taken out for none. */
function fdWithLocator(parameters, id) {
  const rest = String(parameters || "").split(/[\s,;&]+/).filter(p => p && !/^geocode=/i.test(p));
  return [...rest, ...(id ? [`geocode=${id}`] : [])].join(" ");
}

/** The locator an Address names in its parameters, or "" for the organization's default. */
const fdLocatorOf = parameters => (/(?:^|[\s,;&])geocode=([0-9a-f]{32})(?=$|[\s,;&])/i.exec(String(parameters || ""))?.[1] || "").toLowerCase();

const FD_LOCATION_TYPES = ["geopoint", "geotrace", "geoshape"];

/**
 * A Location list (ADR-362 §5.17): the select_one row given, when it searches a layer and the row right after it is the
 * hidden location question whose calculation reads, from the same layer, the geometry of the feature whose field holds
 * this question's answer. Null for any other row. The pair is what the designer writes, read back as it wrote it.
 */
function fdPairOf(row, rows = fdSheet("survey").rows) {
  const survey = fdSheet("survey");
  const { base, list } = fdType(row);
  if (base !== "select_one" || !list) return null;
  const search = /search\(\s*"[^"?]*\?url=([^"&]+)[^"]*"\s*\)/.exec(fdGet(survey, row, "appearance"));
  const next = rows[rows.indexOf(row) + 1];
  if (!search || !next || !FD_LOCATION_TYPES.includes(fdType(next).base)) return null;
  if (!fdGet(survey, next, "appearance").split(/\s+/).includes("hidden")) return null;
  const call = /^pulldata\(\s*"@layer"\s*,\s*"getValue"\s*,\s*"geometry"\s*,\s*"([^"]+)"\s*,\s*concat\(\s*"([A-Za-z_][A-Za-z0-9_]*) = ('?)"\s*,\s*\$\{([^}\s]+)\}\s*(?:,\s*"'"\s*)?\)\s*\)$/
    .exec(fdGet(survey, next, "calculation").trim());
  // The name it reads is not compared: while the question's name is being typed it is briefly something else, and the
  // calculation follows it once it is a name again (the input handler); the check says so if the two disagree at Save.
  if (!call || call[1] !== search[1]) return null;
  return { row, location: next, url: call[1], field: call[2], quoted: call[3] === "'" };
}

/** The calculation a Location list's location question is given: the chosen feature's geometry, by its field's value. */
const fdPairCalculation = (url, field, name, quoted) => quoted
  ? `pulldata("@layer", "getValue", "geometry", "${url}", concat("${field} = '", \${${name}}, "'"))`
  : `pulldata("@layer", "getValue", "geometry", "${url}", concat("${field} = ", \${${name}}))`;

/** What an appearance is called on screen, its XLSForm word after it. */
const FD_APPEARANCE_WORDS = {
  multiline: "Several lines", signature: "Signature", draw: "Drawing", annotate: "Drawn over a photo", "month-year": "Month and year", year: "Year only",
  minimal: "Dropdown", likert: "Likert scale", rating: "Stars", "field-list": "All on one page", "table-list": "As a table",
  geocode: "Address search",
};

/** What a type is called on its card. */
const fdTypeWord = (base, appearance) => {
  const app = String(appearance || "").split(/\s+/);
  const hit = FD_TYPES.find(t => t.type === base && t.appearance && app.includes(t.appearance))
    || FD_TYPES.find(t => t.type === base && !t.appearance && !t.constraint);
  return hit ? hit.word : base === "select_one_from_file" ? "Single choice from a file"
    : base === "select_multiple_from_file" ? "Multiple choice from a file" : base || "Row";
};

/**
 * What a card and the Edit panel call a row: the type Add made it as, which an Email or a Website knows by its rule and a
 * Page by its appearance (ADR-362 §5.6), else the word for its type.
 */
function fdRowWord(node) {
  const survey = fdSheet("survey");
  if (node.kind === "question") return fdSpecOf(node.row)?.word || fdTypeWord(fdType(node.row).base, fdGet(survey, node.row, "appearance"));
  if (node.kind === "group") return fdSpecOf(node.row)?.word || "Group";
  return "Repeat";
}

/** The appearances this server honours, by the types they go on — FormCatalog.SupportedAppearances. */
const FD_APPEARANCES = {
  multiline: ["text"], geocode: ["text"], signature: ["image"], draw: ["image"], "month-year": ["date"], year: ["date"],
  minimal: ["select_one", "select_multiple", "select_one_from_file", "select_multiple_from_file", "barcode"], "hidden-answer": ["barcode"],
  likert: ["select_one", "select_one_from_file"], rating: ["range"],
  "field-list": ["begin group", "begin repeat"], "table-list": ["begin group", "begin repeat"],
};

/** Survey columns the designer edits; any other with a value is listed and kept as written. */
const FD_EDITED = new Set(["type", "name", "label", "hint", "required", "relevant", "constraint", "constraint_message",
  "default", "appearance", "read_only", "readonly", "calculation", "parameters", "repeat_count"]);

/** Columns that carry a language after `::`. */
const FD_TRANSLATED = new Set(["label", "hint", "constraint_message", "required_message", "guidance_hint"]);

/**
 * Whether the designer edits a survey column: one it knows, and for a column that carries a language, only the language it
 * writes — `label::English` is kept as written when the designer edits `label::Türkçe (tr)`.
 */
function fdEdits(column) {
  const c = String(column).trim();
  const base = fdBase(c);
  if (!FD_EDITED.has(base)) return false;
  if (!FD_TRANSLATED.has(base)) return !c.includes("::");
  return c.toLowerCase() === fdLangCol(base).toLowerCase();
}

// ------------------------------------------------------------------------------------------------- the model's cells

const fdSheet = name => fdState.model.sheets.find(s => String(s.name).toLowerCase() === name);

/** The sheet, made when the form has none (a blank form has all three). */
function fdSheetMade(name, columns) {
  let sheet = fdSheet(name);
  if (!sheet) {
    sheet = { name, columns: [...columns], rows: [] };
    fdState.model.sheets.push(sheet);
  }
  return sheet;
}

const fdBase = column => String(column || "").split("::")[0].trim().toLowerCase();
const fdCol = (sheet, name) => sheet.columns.findIndex(c => String(c).trim().toLowerCase() === name.toLowerCase());

/** A column name with the language the designer edits, for the columns that carry one. */
const fdLangCol = name => FD_TRANSLATED.has(name) && fdState.lang ? `${name}::${fdState.lang}` : name;

function fdGet(sheet, row, name) {
  const i = fdCol(sheet, fdLangCol(name));
  return i < 0 ? "" : String(row[i] ?? "");
}

/** Writes a cell, adding the column when it is new and there is something to write; trailing empties are dropped. */
function fdPut(sheet, row, name, value) {
  const column = fdLangCol(name);
  let i = fdCol(sheet, column);
  const text = String(value ?? "");
  if (i < 0) {
    if (!text) return;
    sheet.columns.push(column);
    i = sheet.columns.length - 1;
  }
  while (row.length <= i) row.push("");
  row[i] = text;
  while (row.length && row[row.length - 1] === "") row.pop();
}

/** The type cell read: its base (`select_one`, `begin group`, …) and its list, for a select. */
function fdType(row) {
  const raw = fdGet(fdSheet("survey"), row, "type").trim().replace(/\s+/g, " ");
  const select = /^(select[_ ]one|select[_ ]multiple|select_one_from_file|select_multiple_from_file|rank)\s+(\S+)/i.exec(raw);
  if (select) return { base: select[1].toLowerCase().replace(" ", "_"), list: select[2] };
  const lower = raw.toLowerCase().replace(/_/g, " ");
  if (/^(begin|end) (group|repeat)$/.test(lower)) return { base: lower, list: null };
  return { base: raw, list: null };
}

/** The language the designer writes labels in: plain `label` when the form has it, else its default language's. */
function fdLanguageOf(model) {
  const survey = model.sheets.find(s => String(s.name).toLowerCase() === "survey");
  const settings = model.sheets.find(s => String(s.name).toLowerCase() === "settings");
  const columns = (survey?.columns || []).map(c => String(c).trim());
  if (!columns.length || columns.some(c => c.toLowerCase() === "label")) return "";
  const at = settings ? settings.columns.findIndex(c => String(c).trim().toLowerCase() === "default_language") : -1;
  const named = at >= 0 ? String(settings.rows[0]?.[at] || "").trim() : "";
  if (named && columns.some(c => c.toLowerCase() === `label::${named}`.toLowerCase())) return named;
  const first = columns.find(c => /^label::/i.test(c));
  return first ? first.slice(first.indexOf("::") + 2) : "";
}

/** The survey's rows as the form nests them: groups and repeats with their children, and blank rows left out. */
function fdTree() {
  const rows = fdSheet("survey").rows;
  const root = { kind: "root", children: [], start: -1, end: rows.length };
  const stack = [root];
  let partner = -1;
  rows.forEach((row, i) => {
    // A Location list's location row is part of its card (ADR-362 §5.17): moved, deleted and drawn with it.
    if (i === partner) return;
    const { base } = fdType(row);
    if (!base) return;
    const top = stack[stack.length - 1];
    if (base === "begin group" || base === "begin repeat") {
      const node = { kind: base === "begin group" ? "group" : "repeat", row, start: i, end: rows.length - 1, children: [], parent: top };
      top.children.push(node);
      stack.push(node);
    } else if (base === "end group" || base === "end repeat") {
      if (stack.length > 1) stack.pop().end = i;
    } else {
      const pair = base === "select_one" ? fdPairOf(row, rows) : null;
      if (pair) partner = i + 1;
      top.children.push({ kind: "question", row, start: i, end: pair ? i + 1 : i, parent: top, pair: !!pair });
    }
  });
  return root;
}

/** Every node of the tree, in the order the form asks them. */
function fdWalk(node, out = []) {
  for (const child of node.children) {
    out.push(child);
    if (child.children) fdWalk(child, out);
  }
  return out;
}

const fdNodeOf = row => fdWalk(fdTree()).find(n => n.row === row) || null;

/** Every name in the survey, for keeping a new one unique. */
const fdNames = except => new Set(fdSheet("survey").rows.filter(r => r !== except).map(r => fdGet(fdSheet("survey"), r, "name")).filter(Boolean));

/** A label as a field name: Latin letters, digits and underscores, starting with a letter, as a column must. */
function fdSlug(text) {
  const map = { ç: "c", ğ: "g", ı: "i", İ: "i", ö: "o", ş: "s", ü: "u", Ç: "c", Ğ: "g", Ö: "o", Ş: "s", Ü: "u" };
  let slug = String(text || "").replace(/[çğıİöşüÇĞÖŞÜ]/g, c => map[c]).normalize("NFD").replace(/[̀-ͯ]/g, "")
    .toLowerCase().replace(/[^a-z0-9]+/g, "_").replace(/^_+|_+$/g, "").slice(0, 40).replace(/_+$/, "");
  if (!slug) slug = "question";
  if (/^[0-9]/.test(slug)) slug = `q_${slug}`;
  return slug;
}

function fdUnique(base, taken) {
  if (!taken.has(base)) return base;
  for (let i = 2; ; i++) if (!taken.has(`${base}_${i}`)) return `${base}_${i}`;
}

// ------------------------------------------------------------------------------------------------------- choices

const fdListCol = sheet => { const i = fdCol(sheet, "list_name"); return i >= 0 ? "list_name" : fdCol(sheet, "list name") >= 0 ? "list name" : "list_name"; };

function fdChoices(list) {
  const sheet = fdSheetMade("choices", ["list_name", "name", "label"]);
  const column = fdListCol(sheet);
  return sheet.rows.filter(r => fdGet(sheet, r, column) === list);
}

/**
 * A list the designer made for a question is named after it, as Survey123 names it; when the question's name follows its
 * label, so does the list's — only while this question is the one that asks it, so a shared list never moves under another.
 */
function fdRenameOwnList(row, before, after) {
  const { base, list } = fdType(row);
  if (!list || list !== `${before}_list` || fdListUsers(list) !== 1) return;
  const choices = fdSheet("choices");
  const column = fdListCol(choices);
  const taken = new Set(choices.rows.map(r => fdGet(choices, r, column)));
  const renamed = fdUnique(`${after}_list`, taken);
  for (const r of choices.rows) if (fdGet(choices, r, column) === list) fdPut(choices, r, column, renamed);
  fdPut(fdSheet("survey"), row, "type", `${base} ${renamed}`);
}

/** How many select questions use a list — editing a shared list changes every one of them. */
const fdListUsers = list => fdSheet("survey").rows.filter(r => fdType(r).list === list).length;

function fdAddChoice(list, label, after) {
  const sheet = fdSheetMade("choices", ["list_name", "name", "label"]);
  const column = fdListCol(sheet);
  const taken = new Set(fdChoices(list).map(r => fdGet(sheet, r, "name")));
  const row = [];
  fdPut(sheet, row, column, list);
  fdPut(sheet, row, "name", fdUnique(fdSlug(label), taken));
  fdPut(sheet, row, "label", label);
  fdAutoNames.add(row);
  const rows = sheet.rows;
  const own = fdChoices(list);
  const at = after ? rows.indexOf(after) + 1 : own.length ? rows.indexOf(own[own.length - 1]) + 1 : rows.length;
  rows.splice(at, 0, row);
  return row;
}

// ------------------------------------------------------------------------------------------------- rules (relevant)

/** One condition of a rule, as the builder edits it. */
const FD_OPERATORS = {
  choice: [["is", "is"], ["isnot", "is not"], ["answered", "is answered"], ["empty", "is not answered"]],
  multiple: [["includes", "includes"], ["excludes", "does not include"], ["answered", "is answered"], ["empty", "is not answered"]],
  number: [["=", "="], ["!=", "≠"], ["<", "<"], ["<=", "≤"], [">", ">"], [">=", "≥"], ["answered", "is answered"], ["empty", "is not answered"]],
  text: [["is", "is"], ["isnot", "is not"], ["answered", "is answered"], ["empty", "is not answered"]],
};

const fdKindOf = base => base === "select_one" ? "choice" : base === "select_multiple" || base === "rank" ? "multiple"
  : base === "integer" || base === "decimal" || base === "range" ? "number" : "text";

/** A string as XPath writes it: in single quotes, or in double quotes when it holds an apostrophe. */
const fdQuote = v => { const t = String(v); return t.includes("'") ? `"${t.replace(/"/g, "")}"` : `'${t}'`; };

/** A condition as XLSForm writes it. */
function fdConditionText(c) {
  const ref = `\${${c.q}}`;
  if (c.op === "answered") return `${ref} != ''`;
  if (c.op === "empty") return `${ref} = ''`;
  if (c.op === "includes") return `selected(${ref}, ${fdQuote(c.v)})`;
  if (c.op === "excludes") return `not(selected(${ref}, ${fdQuote(c.v)}))`;
  if (c.op === "is") return `${ref} = ${fdQuote(c.v)}`;
  if (c.op === "isnot") return `${ref} != ${fdQuote(c.v)}`;
  const n = String(c.v).trim();
  return `${ref} ${c.op} ${/^-?\d+(\.\d+)?$/.test(n) ? n : fdQuote(n)}`;
}

/** A rule read back into conditions, or null when it was written in a shape the builder does not draw. */
function fdParseRule(text) {
  const rule = String(text || "").trim();
  if (!rule) return { all: true, conditions: [] };
  const hasAnd = / and /.test(rule), hasOr = / or /.test(rule);
  if (hasAnd && hasOr) return null;
  const parts = rule.split(hasOr ? / or / : / and /);
  const conditions = [];
  for (const part of parts) {
    const p = part.trim();
    let m;
    if ((m = /^\$\{(\w+)\}\s*!=\s*''$/.exec(p))) conditions.push({ q: m[1], op: "answered", v: "" });
    else if ((m = /^\$\{(\w+)\}\s*=\s*''$/.exec(p))) conditions.push({ q: m[1], op: "empty", v: "" });
    else if ((m = /^not\(selected\(\$\{(\w+)\},\s*(?:'([^']*)'|"([^"]*)")\)\)$/.exec(p))) conditions.push({ q: m[1], op: "excludes", v: m[2] ?? m[3] });
    else if ((m = /^selected\(\$\{(\w+)\},\s*(?:'([^']*)'|"([^"]*)")\)$/.exec(p))) conditions.push({ q: m[1], op: "includes", v: m[2] ?? m[3] });
    else if ((m = /^\$\{(\w+)\}\s*(=|!=)\s*(?:'([^']*)'|"([^"]*)")$/.exec(p))) conditions.push({ q: m[1], op: m[2] === "=" ? "is" : "isnot", v: m[3] ?? m[4] });
    else if ((m = /^\$\{(\w+)\}\s*(<=|>=|!=|=|<|>)\s*(-?\d+(?:\.\d+)?)$/.exec(p))) conditions.push({ q: m[1], op: m[2], v: m[3] });
    else return null;
  }
  return { all: !hasOr, conditions };
}

/** The questions a rule on this row may ask about: answered before it, and not inside a repeat it is outside of. */
function fdRuleSources(row) {
  const nodes = fdWalk(fdTree());
  const at = nodes.findIndex(n => n.row === row);
  const repeatsOf = node => { const out = []; for (let p = node.parent; p; p = p.parent) if (p.kind === "repeat") out.push(p); return out; };
  const mine = at >= 0 ? repeatsOf(nodes[at]) : [];
  return nodes.slice(0, Math.max(at, 0)).filter(n => n.kind === "question"
    && !["note", "calculate", "hidden"].includes(fdType(n.row).base)
    && repeatsOf(n).every(r => mine.includes(r)));
}

// ----------------------------------------------------------------------------------------------- constraints

/** A constraint read as the builder's limits, or null when it is written another way. */
function fdParseLimits(text, base) {
  const rule = String(text || "").trim();
  if (!rule) return { min: "", max: "", length: "" };
  if (base === "text") {
    const m = /^string-length\(\.\)\s*<=\s*(\d+)$/.exec(rule);
    return m ? { min: "", max: "", length: m[1] } : null;
  }
  let min = "", max = "";
  for (const part of rule.split(/ and /)) {
    const m = /^\.\s*(>=|<=)\s*(-?\d+(?:\.\d+)?)$/.exec(part.trim());
    if (!m) return null;
    if (m[1] === ">=") min = m[2]; else max = m[2];
  }
  return { min, max, length: "" };
}

function fdLimitsText(base, limits) {
  if (base === "text") return limits.length ? `string-length(.) <= ${limits.length}` : "";
  return [limits.min !== "" ? `. >= ${limits.min}` : "", limits.max !== "" ? `. <= ${limits.max}` : ""].filter(Boolean).join(" and ");
}

// ------------------------------------------------------------------------------------------------ opening

/** A blank form: the three sheets, with the columns the designer writes most, and its title. */
function fdBlankModel(title) {
  return {
    format: "xlsform/1",
    sheets: [
      { name: "survey", columns: ["type", "name", "label", "hint", "required", "relevant", "constraint", "constraint_message", "default", "appearance"], rows: [] },
      { name: "choices", columns: ["list_name", "name", "label"], rows: [] },
      { name: "settings", columns: ["form_title", "form_id", "version"], rows: [[title, "", ""]] },
    ],
  };
}

/** `#/item/{id}/design`: reads the form and draws the designer. */
async function showFormDesigner(id) {
  showView("view-formdesign", "content");
  $("fdTitle").translate = true;
  $("fdTitle").textContent = "Form designer";
  $("fdBack").href = pathOf(`#/item/${encodeURIComponent(id)}`);
  // ADR-362 §5.21: the form's tabs in the designer's band — only its manager reaches the designer, so all six.
  const item = tab => pathOf(`#/item/${encodeURIComponent(id)}${tab === "overview" ? "" : `?tab=${tab}`}`);
  $("fdBandTabs").innerHTML = [["overview", "Overview"], ["design", "Design"], ["analyze", "Analyze"], ["data", "Data"],
    ["collaborate", "Collaborate"], ["settings", "Settings"]].map(([tab, label]) => tab === "design"
    ? `<a href="${pathOf(`#/item/${encodeURIComponent(id)}/design`)}" aria-current="page">${label}</a>`
    : `<a href="${item(tab)}">${label}</a>`).join("");
  $("fdCanvas").innerHTML = `<p class="hint">Reading the form…</p>`;
  $("fdPanel").innerHTML = "";
  $("fdTools").innerHTML = "";
  if ($("fdPreviewDialog")?.open) $("fdPreviewDialog").close();
  $("fdProblems").hidden = true;
  $("fdSays").textContent = "";
  // No form, nothing to undo, save or publish: the bar's buttons wait for one (review 38).
  document.querySelector("#view-formdesign .fdacts").hidden = true;
  $("fdState").textContent = "";

  let read;
  try {
    read = await api(`/admin/forms/${encodeURIComponent(id)}`);
  } catch (e) {
    $("fdCanvas").innerHTML = `<p class="bad-inline">${h(e.message || e)}</p>`;
    return;
  }
  document.querySelector("#view-formdesign .fdacts").hidden = false;
  if (!/\/item\/[^/]+\/design/.test(location.pathname)) return;

  const kept = fdKept.get(read.id || id);
  fdState = {
    id: read.id || id,
    title: read.title || "Form",
    // A published form is edited as a draft since §5.13: nothing is read only; Save keeps the draft, and the form's page
    // publishes it again. `live` says it has a published version; `published` (read only) stays for nothing now.
    published: false,
    live: !!read.publication,
    changedSincePublished: !!read.changedSincePublished,
    // The questions the published version asks, so a question added since can say it is not live yet.
    // The location is the layer's geometry and a photo an attachment — neither is a column, and both were published.
    publishedNames: new Set((read.publication?.layers || []).flatMap(l => [...Object.keys(l.columns || {}),
      ...(l.location ? [l.location] : []), ...(l.attachments || [])])),
    model: JSON.parse(kept || JSON.stringify(read.model)),
    // ADR-362 §5.8: the form as it was before each change, and as it was before each undo.
    past: [],
    future: [],
    // The form as the server last gave it, so that a saving can tell whether somebody else changed it since.
    read: read.model,
    over: false,
    shown: kept || JSON.stringify(read.model),
    lastFrom: null,
    lastAt: 0,
    saved: null,
    dirty: !!kept,
    selected: null,
    tab: "add",
    check: null,
    checkTimer: 0,
    checking: 0,
    previewReady: false,
    lastForm: null,
    rawRule: new WeakSet(),
    rawLimits: new WeakSet(),
    // ADR-362 §5.16: the locators an Address may name, null until read; §5.17: the layer a Location list is being added from.
    locators: null,
    ll: null,
  };
  fdReadLocators();
  fdState.lang = fdLanguageOf(fdState.model);
  fdSheetMade("survey", ["type", "name", "label"]);
  fdSheetMade("choices", ["list_name", "name", "label"]);
  fdSheetMade("settings", ["form_title"]);
  if (!fdSheet("settings").rows.length) fdSheet("settings").rows.push([]);
  // The history starts from the form as the designer holds it, its missing sheets made.
  fdState.shown = JSON.stringify(fdState.model);
  // The form as the server holds it: undoing back to it is back to saved. Unknown when the tab kept unsaved changes.
  fdState.saved = kept ? null : fdState.shown;

  $("fdTitle").translate = false;
  $("fdTitle").textContent = fdState.title;
  document.title = `${fdState.title} · Designer`;
  fdDrawBar();
  fdDrawHistory();
  fdDrawNotices();
  fdDrawCanvas();
  fdState.toolsOpen = !window.matchMedia("(max-width: 1279px)").matches;
  fdDrawRail();
  fdSelectTab("add", false);
  fdSay(kept ? "Your unsaved changes to this form are back. Save keeps them; leaving the tab loses them." : "");
  fdScheduleCheck(0);
  $("fdTitle").focus();
}

function fdSay(text) { $("fdSays").textContent = text; }

/** The bar: Save, and what state the form is in. */
function fdDrawBar() {
  const save = $("fdSave");
  save.disabled = fdState.published || !fdState.dirty;
  save.setAttribute("aria-describedby", "fdState");
  // Publish from the designer, as Survey123's top bar has it: the form's page shows what it does before anything is done.
  const publish = $("fdPublish");
  publish.hidden = false;
  publish.textContent = fdState.live ? "Publish again…" : "Publish…";
  publish.disabled = fdState.dirty || (fdState.live && !fdState.changedSincePublished);
  // Written only when it changes: a status region rewritten on every keystroke is read out on every keystroke.
  const said = fdState.dirty ? "Unsaved changes" : fdState.live && fdState.changedSincePublished ? "Saved — publish again to go live" : "Saved";
  if ($("fdState").textContent !== said) $("fdState").textContent = said;
  $("fdState").className = `fdstate${fdState.dirty ? " dirty" : ""}`;
}

/** What this form uses that the designer does not edit, said once at the top: it is kept, not dropped. */
function fdDrawNotices() {
  const survey = fdSheet("survey");
  const unedited = new Set();
  survey.columns.forEach((c, i) => {
    if (!fdEdits(c) && survey.rows.some(r => String(r[i] ?? "") !== "")) unedited.add(String(c));
  });
  const sheets = fdState.model.sheets.map(s => s.name).filter(n => !["survey", "choices", "settings"].includes(String(n).toLowerCase()));
  const parts = [];
  // Its own box, apart from the columns note: one is how saving works here, the other is what the designer leaves alone.
  $("fdLive").hidden = !fdState.live;
  $("fdLive").innerHTML = fdState.live ? `<p><b>This form is published.</b> Changes saved here are a draft: the people
    filling it in get them when it is published again. A new question becomes a new field; a question taken out keeps its
    field and its answers; a question's type and the layer name cannot change.</p>` : "";
  const live = "";
  if (unedited.size) parts.push(`the columns ${[...unedited].map(c => `<code>${h(c)}</code>`).join(", ")}`);
  if (sheets.length) parts.push(`the sheets ${sheets.map(s => `<code>${h(s)}</code>`).join(", ")}`);
  const box = $("fdNotices");
  box.hidden = !parts.length && !live;
  box.innerHTML = live + (parts.length ? `<p><b>This form uses what the designer does not edit:</b> ${parts.join(" and ")}. They are
    kept exactly as written, travel with the XLSForm, and are edited in the workbook.${fdState.lang
      ? ` Labels are edited in <b>${h(fdState.lang)}</b>, the form's default language.` : ""}</p>` : "");
}

/** Marks the form changed: kept for this tab, Save offered, and checked again shortly. */
function fdChanged(redrawCanvas = true, keepUndo = false) {
  if (!keepUndo) fdState.undo = null;
  const now = JSON.stringify(fdState.model);
  fdState.dirty = now !== fdState.saved;
  fdRecord(now);
  fdKept.set(fdState.id, now);
  fdDrawBar();
  if (redrawCanvas) fdDrawCanvas();
  fdScheduleCheck(700);
}

// --------------------------------------------------------------------------------------------------- the canvas

function fdDrawCanvas() {
  const canvas = $("fdCanvas");
  const had = document.activeElement && canvas.contains(document.activeElement)
    ? { key: document.activeElement.closest("[data-fd-key]")?.dataset.fdKey, act: document.activeElement.dataset.fdAct } : null;
  const tree = fdTree();
  const survey = fdSheet("survey");
  const problems = fdState.check?.refusals || [];
  const rowOf = node => fdSheet("survey").rows.indexOf(node.row) + 2;

  const nodes = fdWalk(tree);
  const stop = fdState.selected && nodes.some(n => n.row === fdState.selected) ? fdState.selected : nodes[0]?.row;
  // Each question numbered as the form will be, in a gutter beside it (§5.9); what is not shown gets no number.
  let number = 0;
  const card = (node, index, siblings) => {
    const { base, list } = fdType(node.row);
    const key = fdKey(node.row);
    const label = fdGet(survey, node.row, "label");
    const name = fdGet(survey, node.row, "name");
    const required = /^(yes|true|true\(\))$/i.test(fdGet(survey, node.row, "required").trim());
    const shownWhen = fdGet(survey, node.row, "relevant").trim();
    const flagged = problems.some(p => String(p.sheet).toLowerCase() === "survey" && (p.row === rowOf(node) || (node.pair && p.row === rowOf(node) + 1)));
    const selected = fdState.selected === node.row;
    const word = fdRowWord(node);
    const hint = fdGet(survey, node.row, "hint");
    const options = list && !node.pair && (base === "select_one" || base === "select_multiple" || base === "rank") ? fdChoices(list) : [];
    const counted = node.kind === "question" && !["hidden", "calculate"].includes(base);
    const at = counted ? ++number : 0;
    const head = `
      <div class="fdqhead">
        ${at ? `<span class="fdqnum" aria-hidden="true">${at}</span>` : ""}
        <button type="button" class="fdqpick" data-fd-act="pick" aria-pressed="${selected}" tabindex="${node.row === stop ? 0 : -1}"
          aria-keyshortcuts="Alt+ArrowUp Alt+ArrowDown Delete">
          <span class="fdqlabel">${label ? `<bdi translate="no">${h(label)}</bdi>` : `<i>No label</i>`}${required ? ` <span class="fdreq" aria-hidden="true">*</span><span class="sr-only">Required</span>` : ""}</span>
          ${hint ? `<span class="fdqhint"><bdi translate="no">${h(hint)}</bdi></span>` : ""}
          ${fdMockOf(node, options)}
          <span class="fdqname"><span class="fdqtype">${h(word)}</span> · <code>${h(name || "—")}</code>${fdState.live && node.kind === "question" && name && !fdState.publishedNames.has(name)
            && !["note", "begin group", "begin repeat"].includes(base) ? ` · <span class="fdnew">new, not published</span>` : ""}${shownWhen ? ` · <span class="fdrule">shown when a rule holds</span>` : ""}${
            flagged ? ` · <span class="fdflag">needs a change</span>` : ""}</span>
        </button>
        ${fdState.published || !selected ? "" : `<span class="fdqacts">
          <button type="button" class="ghost tiny fdicon" data-fd-act="up" aria-label="Move ${h(label || name)} up"${index === 0 && node.parent.kind === "root" ? " disabled" : ""}><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><path d="M12 19V5M6 11l6-6 6 6"/></svg></button>
          <button type="button" class="ghost tiny fdicon" data-fd-act="down" aria-label="Move ${h(label || name)} down"${index === siblings.length - 1 && node.parent.kind === "root" ? " disabled" : ""}><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><path d="M12 5v14M6 13l6 6 6-6"/></svg></button>
          <button type="button" class="ghost tiny fdicon" data-fd-act="copy" aria-label="Duplicate ${h(label || name)}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><rect x="9" y="9" width="11" height="11" rx="2"/><path d="M5 15V6a2 2 0 0 1 2-2h8"/></svg></button>
          <button type="button" class="ghost tiny fdicon" data-fd-act="delete" aria-label="Delete ${h(label || name)}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><path d="M6 6l12 12M18 6 6 18"/></svg></button>
        </span>`}
      </div>`;
    const inner = node.children
      ? `<div class="fdchildren">${node.children.length ? node.children.map((c, i) => card(c, i, node.children)).join("")
        : `<p class="hint fdempty">${node.kind === "repeat" ? "Empty. Choose this repeat and add a question: it goes inside."
          : fdRowWord(node) === "Page" ? "Empty. Choose this page and add a question: it goes inside."
          : "Empty. Choose this group and add a question: it goes inside."}</p>`}</div>` : "";
    const across = fdIsGrid(node) ? fdGridColumns(node) : 0;
    return `<div class="fdq fd${node.kind}${fdIsGrid(node) ? " fdgridq" : ""}${fdIsGrid(node.parent) ? " fdgridrow" : ""}${selected ? " on" : ""}${flagged ? " flagged" : ""}" data-fd-key="${key}"${across ? ` style="--fd-cols:${across}"` : ""}>${head}${inner}</div>`;
  };

  const settings = fdSheet("settings");
  const formTitle = fdGet(settings, settings.rows[0], "form_title") || fdState.title;
  const look = name => fdGet(settings, settings.rows[0], name);
  const hex = v => /^#[0-9a-f]{6}$/i.test(v) ? v : "";
  const head = hex(look("graticula:header_color")), headInk = hex(look("graticula:header_text_color"));
  const description = look("graticula:description");
  const pageColour = hex(look("graticula:page_color"));
  canvas.style.background = pageColour || "";
  // ADR-362 §5.28: the answers' colours and the picture behind the page, as the form shows them (ux review 61).
  const inputColour = hex(look("graticula:input_color")), inputInk = hex(look("graticula:input_text_color"));
  if (inputColour) canvas.style.setProperty("--fd-input", inputColour); else canvas.style.removeProperty("--fd-input");
  if (inputInk) canvas.style.setProperty("--fd-input-ink", inputInk); else canvas.style.removeProperty("--fd-input-ink");
  const pagePicture = look("graticula:page_image").trim();
  canvas.style.backgroundImage = pagePicture && /^[^/\\]+$/.test(pagePicture)
    ? `url("/sharing/rest/content/items/${encodeURIComponent(fdState.id)}/resources/media/${encodeURIComponent(pagePicture)}")` : "";
  canvas.style.backgroundSize = pagePicture ? "cover" : "";
  canvas.innerHTML = `<div class="fdsheet">
    <div class="fdformhead themed"${head || headInk ? ` style="${head ? `--fd-head:${head};` : ""}${headInk ? `--fd-head-ink:${headInk};` : ""}"` : ""}><h2 class="fdformtitle"><bdi translate="no">${h(formTitle)}</bdi></h2></div>
    ${description ? `<p class="fdformdesc"><bdi translate="no">${h(description.split(/\n\s*\n/)[0])}</bdi></p>` : ""}
    ${tree.children.length ? tree.children.map((c, i) => card(c, i, tree.children)).join("")
      : `<p class="hint fdempty">No questions yet. ${fdState.published ? "" : "Choose a type under <b>Add</b> to ask the first one."}</p>`}</div>`;

  if (had?.key) {
    const back = canvas.querySelector(`[data-fd-key="${had.key}"] [data-fd-act="${had.act || "pick"}"]`)
      || canvas.querySelector(`[data-fd-key="${had.key}"] [data-fd-act="pick"]`);
    if (back && !back.disabled) back.focus({ preventScroll: false });
    else canvas.querySelector(`[data-fd-key="${had.key}"] [data-fd-act="pick"]`)?.focus();
  }
  fdUndoOffer(fdState.undo);
}

/** How many columns a grid's table has: its list's choices. */
function fdGridColumns(node) {
  const list = fdType(node.children[0]?.row || []).list || fdListOf(node.row);
  return Math.max(1, list ? fdChoices(list).length : 0);
}

/**
 * What a question looks like on the form, drawn under its label in the canvas (§5.9): a box for text, circles for a
 * single choice, stars for a rating. Only a picture — hidden from a screen reader, whose card already says the type.
 */
function fdMockOf(node, options) {
  if (node.kind !== "question") {
    if (!fdIsGrid(node)) return "";
    const list = fdType(node.children[0]?.row || []).list || fdListOf(node.row);
    const columns = list ? fdChoices(list).map(r => fdGet(fdSheet("choices"), r, "label") || fdGet(fdSheet("choices"), r, "name")) : [];
    return columns.length ? `<span class="fdmk fdmk-gridhead" aria-hidden="true" style="--fd-cols:${columns.length}"><span></span>${
      columns.map(c => `<span><bdi translate="no">${h(c)}</bdi></span>`).join("")}</span>` : "";
  }
  const row = node.row;
  const { base } = fdType(row);
  const spec = fdSpecOf(row);
  const kind = spec?.key || base;
  const choice = r => fdGet(fdSheet("choices"), r, "label") || fdGet(fdSheet("choices"), r, "name");
  const box = (cls = "", inside = "") => `<span class="fdmk-box ${cls}">${inside}</span>`;
  const wrap = inner => `<span class="fdmk" aria-hidden="true">${inner}</span>`;
  if (fdIsGrid(node.parent)) {
    return `<span class="fdmk fdmk-gridline" aria-hidden="true">${
      options.map(() => `<span class="fdmk-dot"></span>`).join("")}</span>`;
  }
  const few = options.slice(0, 5);
  const more = options.length > few.length ? `<span class="fdmk-more">and ${options.length - few.length} more</span>` : "";
  switch (kind) {
    case "multiline": return wrap(box("tall"));
    case "email": return wrap(box("", fdGlyph("email")));
    case "website": return wrap(box("", fdGlyph("website")));
    case "barcode": return wrap(`<span class="fdmk-row">${box()}${box("square", fdGlyph("barcode"))}</span>`);
    case "note": case "hidden": case "calculate": return "";
    case "integer": case "decimal": return wrap(box("short"));
    case "slider": return wrap(`<span class="fdmk-slider"><span class="fdmk-thumb"></span></span>`);
    case "rating": {
      const end = Number(/end=(\d+)/.exec(fdGet(fdSheet("survey"), row, "parameters"))?.[1]) || 5;
      return wrap(`<span class="fdmk-stars">${fdGlyph("rating").repeat(Math.min(10, Math.max(1, end)))}</span>`);
    }
    case "date": return wrap(box("short", fdGlyph("date")));
    case "time": return wrap(box("short", fdGlyph("time")));
    case "dateTime": return wrap(`<span class="fdmk-row">${box("short", fdGlyph("date"))}${box("short", fdGlyph("time"))}</span>`);
    case "geopoint": case "geotrace": case "geoshape": return wrap(`<span class="fdmk-map">${fdGlyph(kind)}</span>`);
    case "address": case "locationlist": return wrap(box("", fdGlyph(kind)));
    case "image": case "signature": case "draw": case "annotate": case "file": case "audio":
      return wrap(`<span class="fdmk-drop">${fdGlyph(kind)}</span>`);
    case "acknowledge": return wrap(`<span class="fdmk-opt"><span class="fdmk-check"></span></span>`);
    case "dropdown": return wrap(box("", `<svg class="fdglyph" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true" focusable="false"><path d="m7 10 5 5 5-5"/></svg>`));
    case "likert": return wrap(`<span class="fdmk-likert" style="--fd-cols:${Math.max(1, options.length)}">${
      options.map(r => `<span><span class="fdmk-dot"></span><span class="fdmk-word"><bdi translate="no">${h(choice(r))}</bdi></span></span>`).join("")}</span>`);
    case "rank": return wrap(`<span class="fdmk-opts">${few.map((r, i) =>
      `<span class="fdmk-opt"><span class="fdmk-num">${i + 1}</span><span><bdi translate="no">${h(choice(r))}</bdi></span></span>`).join("")}${more}</span>`);
    case "select_one": case "select_multiple": return wrap(`<span class="fdmk-opts">${few.map(r =>
      `<span class="fdmk-opt"><span class="${kind === "select_one" ? "fdmk-dot" : "fdmk-check"}"></span><span><bdi translate="no">${h(choice(r))}</bdi></span></span>`).join("")}${more}</span>`);
    default: return wrap(box());
  }
}

/** Moves a block among its siblings, into a group beside it, or out of the one it is in — Survey123's arrows. */
function fdMove(node, dir) {
  const rows = fdSheet("survey").rows;
  const siblings = node.parent.children;
  const k = siblings.indexOf(node);
  const other = siblings[k + dir];
  const block = rows.slice(node.start, node.end + 1);
  let at;
  if (other) at = dir < 0 ? (other.children ? other.end : other.start) : (other.children ? other.start + 1 : other.end + 1);
  else if (node.parent.kind !== "root") at = dir < 0 ? node.parent.start : node.parent.end + 1;
  else return false;
  if (dir < 0) { rows.splice(node.start, block.length); rows.splice(at, 0, ...block); }
  else { rows.splice(at, 0, ...block); rows.splice(node.start, block.length); }
  return true;
}

function fdDelete(node) {
  const survey = fdSheet("survey");
  const lists = survey.rows.slice(node.start, node.end + 1).map(r => fdType(r).list).filter(Boolean);
  survey.rows.splice(node.start, node.end - node.start + 1);
  // A list nobody asks any more goes with its question, as Survey123's designer removes it.
  const choices = fdSheet("choices");
  for (const list of new Set(lists)) {
    if (fdListUsers(list) === 0) choices.rows = choices.rows.filter(r => fdGet(choices, r, fdListCol(choices)) !== list);
  }
}

function fdDuplicate(node) {
  const survey = fdSheet("survey");
  const copies = survey.rows.slice(node.start, node.end + 1).map(r => [...r]);
  const taken = fdNames(null);
  for (const row of copies) {
    const name = fdGet(survey, row, "name");
    if (name && !/^end /.test(fdType(row).base)) {
      const unique = fdUnique(`${name}_copy`, taken);
      taken.add(unique);
      fdPut(survey, row, "name", unique);
    }
  }
  survey.rows.splice(node.end + 1, 0, ...copies);
  return copies[0];
}

/** A grid (ADR-362 §5.7): a group with the table-list appearance. */
const fdIsGrid = node => node?.kind === "group" && fdGet(fdSheet("survey"), node.row, "appearance").split(/\s+/).includes("table-list");

/** The grid a chosen card is, or is a row of; null when it is neither. */
const fdGridOf = node => fdIsGrid(node) ? node : fdIsGrid(node?.parent) ? node.parent : null;

/** The list a card's choices are edited in: a question's own, or, for a grid, the one its rows share. */
function fdListOf(row) {
  const node = row && fdNodeOf(row);
  if (fdIsGrid(node)) {
    const first = node.children.find(c => c.kind === "question" && fdType(c.row).list);
    return first ? fdType(first.row).list : null;
  }
  return row ? fdType(row).list : null;
}

/** Adds a row to a grid: a single choice over the grid's own list, after the chosen row or at the grid's end. */
function fdAddGridRow(grid, chosen) {
  const survey = fdSheet("survey");
  const first = grid.children.find(c => c.kind === "question" && fdType(c.row).list);
  const list = first ? fdType(first.row).list : null;
  if (!list) return null;
  const at = chosen && chosen !== grid ? chosen.end + 1 : grid.end;
  const row = [];
  fdPut(survey, row, "type", `select_one ${list}`);
  fdPut(survey, row, "name", fdUnique("row", fdNames(null)));
  fdPut(survey, row, "label", fdT("Row {0}", grid.children.length + 1));
  fdAutoNames.add(row);
  survey.rows.splice(at, 0, row);
  return row;
}

/** Adds a question of a type: inside the chosen group or repeat, after the chosen question, or at the end. */
function fdAdd(spec) {
  const survey = fdSheet("survey");
  const rows = survey.rows;
  const chosen = fdState.selected ? fdNodeOf(fdState.selected) : null;
  // After a grid, chosen by its Add a question after the grid: past its end, not inside it.
  // Honoured only while the grid it was asked from, or one of its rows, is still the chosen card.
  const after = fdState.addAfter && fdGridOf(chosen)?.row === fdState.addAfter ? fdGridOf(chosen) : null;
  fdState.addAfter = null;
  let at = after ? after.end + 1 : chosen ? (chosen.children ? chosen.end : chosen.end + 1) : rows.length;
  // Trailing blank rows stay last, so a workbook's spacing is not moved by an add at the end.
  if (!chosen && !after) while (at > 0 && !fdType(rows[at - 1]).base) at--;
  // The first label is written in the author's language: it is the form's text, and a Turkish author's form said
  // "Question" to its respondents while the designer's card showed it translated (review 34).
  // A grid's first label is its type's name: its prompt is its table's caption and its region's name too (review 35).
  const label = fdT(spec.container ? (spec.key === "repeat" ? "Repeat" : spec.page ? "Page" : spec.grid ? "Single choice grid" : "Group") : spec.type === "note" ? "Note" : "Question");
  const name = fdUnique(spec.container ? spec.key : fdSlug(spec.word), fdNames(null));
  const row = [];
  let typeCell = spec.type;
  if (spec.choices) {
    const list = fdUnique(`${name}_list`, new Set(fdSheetMade("choices", ["list_name", "name", "label"]).rows.map(r => fdGet(fdSheet("choices"), r, fdListCol(fdSheet("choices"))))));
    typeCell = `${spec.type} ${list}`;
    fdAddChoice(list, fdT("Choice 1"));
    fdAddChoice(list, fdT("Choice 2"));
  }
  fdPut(survey, row, "type", typeCell);
  fdPut(survey, row, "name", name);
  fdPut(survey, row, "label", label);
  if (spec.appearance) fdPut(survey, row, "appearance", spec.appearance);
  if (spec.parameters) fdPut(survey, row, "parameters", spec.parameters);
  if (spec.constraint) fdPut(survey, row, "constraint", spec.constraint);
  if (spec.page) {
    const settings = fdSheet("settings");
    const style = fdGet(settings, settings.rows[0], "style").split(/\s+/).filter(Boolean);
    if (!style.includes("pages")) fdPut(settings, settings.rows[0], "style", [...style, "pages"].join(" "));
  }
  fdAutoNames.add(row);
  const added = [row];
  if (spec.grid) {
    // Two rows and three columns to start with, the list shared, so a choice changed in one row is changed in all.
    const list = fdUnique(`${name}_list`, new Set(fdSheetMade("choices", ["list_name", "name", "label"]).rows.map(r => fdGet(fdSheet("choices"), r, fdListCol(fdSheet("choices"))))));
    for (const words of ["Choice 1", "Choice 2", "Choice 3"]) fdAddChoice(list, fdT(words));
    const taken = fdNames(null);
    taken.add(name);
    for (const words of ["Row 1", "Row 2"]) {
      const q = [];
      const qName = fdUnique("row", taken);
      taken.add(qName);
      fdPut(survey, q, "type", `select_one ${list}`);
      fdPut(survey, q, "name", qName);
      fdPut(survey, q, "label", fdT(words));
      fdAutoNames.add(q);
      added.push(q);
    }
  }
  if (spec.container) {
    const end = [];
    fdPut(survey, end, "type", spec.key === "repeat" ? "end repeat" : "end group");
    added.push(end);
  }
  rows.splice(at, 0, ...added);
  return row;
}

// ------------------------------------------------------------------------------------------------------ the panel

/**
 * The rail's tools, on the left (§5.9). The chosen question's properties are not a tab any more: they are the right
 * column, always open, as Survey123's are; "edit" draws them and leaves the rail where it was.
 */
const FD_TABS = [["add", "Add"], ["settings", "Settings"], ["appearance", "Appearance"]];

function fdSelectTab(tab, focus = true) {
  if (tab === "edit") { fdDrawEdit(); return; }
  if (tab === "preview") { fdOpenPreview(); return; }
  fdState.tab = tab;
  for (const [key] of FD_TABS) {
    const button = $(`fdTab-${key}`);
    button.setAttribute("aria-selected", String(key === tab));
    button.tabIndex = key === tab ? 0 : -1;
  }
  if (tab === "add") fdDrawAdd();
  else if (tab === "settings") fdDrawSettings();
  else fdDrawAppearance();
  fdDrawEdit();
  if (focus) $(`fdTab-${tab}`).focus();
}

/** Preview, from the bar: the form as a phone draws it, in a dialog over the designer. */
function fdOpenPreview() {
  const dialog = $("fdPreviewDialog");
  if (!dialog.open) dialog.showModal();
  fdShowPreview();
}

/** The rail is a column of tabs beside the tools, and a row of them above when the screen is too narrow for three. */
const fdRailAcross = () => window.matchMedia("(max-width: 960px)").matches;
/**
 * The tools close to the rail, as Survey123's do, and leave the form the room (§5.9). Open on a wide screen, closed
 * under 1280 px, where three full columns would leave the form too narrow; one column has no rail to close to.
 */
function fdDrawRail() {
  $("fdTabs")?.setAttribute("aria-orientation", fdRailAcross() ? "horizontal" : "vertical");
  const open = fdRailAcross() || fdState?.toolsOpen !== false;
  document.querySelector("#view-formdesign .fdgrid")?.classList.toggle("toolsclosed", !open);
  for (const [key] of FD_TABS) $(`fdTab-${key}`)?.setAttribute("aria-expanded", String(open));
}
window.matchMedia("(max-width: 960px)").addEventListener?.("change", fdDrawRail);
/** A question just added, brought into view: the drawer over the form put away, the card scrolled to (review 39). */
function fdShowNew(row) {
  if (fdToolsFloat() && fdState.toolsOpen) { fdState.toolsOpen = false; fdDrawRail(); }
  if (!fdNarrow()) fdCardButton(row)?.closest(".fdq")?.scrollIntoView({ block: "nearest" });
}
/** After an Add the label field takes focus; in one column it sits in the properties above the tools, so it is scrolled to (review 39 round 3). */
function fdFocusNewLabel() {
  const label = $("fdLabel");
  if (!label) return;
  label.focus({ preventScroll: true });
  if (fdNarrow()) label.scrollIntoView({ block: "center" });
}

/** Under 1280 px and over 960 the open tools lie over the form rather than narrowing it (review 39). */
const fdToolsFloat = () => window.matchMedia("(min-width: 961px) and (max-width: 1279px)").matches;
document.addEventListener("focusout", event => {
  if (!fdState || !fdToolsFloat() || !fdState.toolsOpen || !(event.target instanceof Element) || !event.target.closest(".fdtools")) return;
  if (event.relatedTarget instanceof Element && event.relatedTarget.closest(".fdtools")) return;
  if (!event.relatedTarget) return;
  fdState.toolsOpen = false;
  fdDrawRail();
});
document.addEventListener("keydown", event => {
  if (event.key !== "Escape" || !fdState || !fdToolsFloat() || !fdState.toolsOpen) return;
  if (!(event.target instanceof Element) || !event.target.closest("#fdTools, .fdtoolhead")) return;
  fdState.toolsOpen = false;
  fdDrawRail();
  $(`fdTab-${fdState.tab}`).focus();
});

function fdDrawAdd() {
  const panel = $("fdTools");
  panel.setAttribute("aria-labelledby", "fdTab-add");
  if (fdState.published) {
    panel.innerHTML = `<p class="hint">A published form's questions cannot be changed yet.</p>`;
    return;
  }
  const chosen = fdState.selected ? fdNodeOf(fdState.selected) : null;
  // Each sentence whole, its card's label a value in it: the page is translated a text at a time (review 35).
  const labelOf = n => fdGet(fdSheet("survey"), n.row, "label") || fdGet(fdSheet("survey"), n.row, "name");
  const after = fdState.addAfter && fdGridOf(chosen)?.row === fdState.addAfter ? fdGridOf(chosen) : null;
  if (!after) fdState.addAfter = null;
  const grid = after ? null : fdGridOf(chosen);
  const where = after ? `A new question goes after the grid ${labelOf(after)}.`
    : grid ? (chosen === grid ? `A new row goes at the end of the grid ${labelOf(grid)}.` : `A new row goes after ${labelOf(chosen)}.`)
    : !chosen ? "A new question goes at the end of the form."
    : chosen.children ? (chosen.kind === "repeat" ? `A new question goes inside the repeat ${labelOf(chosen)}.`
      : fdRowWord(chosen) === "Page" ? `A new question goes inside the page ${labelOf(chosen)}.`
      : `A new question goes inside the group ${labelOf(chosen)}.`)
    : `A new question goes after ${labelOf(chosen)}.`;
  // Inside a grid only a row can go: the server refuses anything but a choice over the grid's list there.
  if (grid) {
    panel.innerHTML = `
      <p class="hint" id="fdAddWhere">${h(where)}</p>
      <p class="hint">Every row of a grid is a single choice over the grid's choices, so a row is all that can be added here.</p>
      <div class="fdtypes"><button type="button" class="fdtype" data-fd-add-row="1" aria-describedby="fdAddWhere">Add a row</button>
        <button type="button" class="fdtype" data-fd-add-after="1">Add a question after the grid</button></div>`;
    fdAttachHelper();
    return;
  }
  panel.innerHTML = `
    <p class="hint" id="fdAddWhere">${h(where)}</p>
    ${FD_SHELVES.map((shelf, i) => `<h4 class="fdshelf" id="fdShelf${i}">${h(shelf)}</h4>
      <div class="fdtypes" role="group" aria-labelledby="fdShelf${i}">
        ${FD_TYPES.filter(t => t.shelf === shelf).map(t => `<button type="button" class="fdtype" data-fd-add="${t.key}" aria-describedby="fdAddWhere">${fdGlyph(t.key)}<span>${h(t.word)}</span></button>`).join("")}
      </div>`).join("")}`;
  fdAttachHelper();
}

// ------------------------------------------------------------------------------------------ the assistant (ADR-348 §4)

/** What the form helper is told: the form's questions as they stand, and the fields of the layer it writes, if any. */
function fdHelperContext() {
  const survey = fdSheet("survey");
  const questions = survey.rows.map(r => ({ type: fdGet(survey, r, "type"), name: fdGet(survey, r, "name"), label: fdGet(survey, r, "label") }))
    .filter(q => q.type && !/^end /.test(q.type.toLowerCase())).slice(0, 200);
  return { form: { title: fdState.title, language: fdState.lang || null }, questions,
    publishedFields: [...fdState.publishedNames].slice(0, 200) };
}

/** Adds the helper's questions where Add would put a new one, each as a row the designer edits like any other. */
function fdAddFromHelper(answer) {
  const survey = fdSheet("survey");
  const { questions, skipped } = asstHelpQuestions(answer && answer.json, fdNames(null));
  if (!questions.length) throw new Error("The assistant wrote no question the designer can add. Ask in other words.");
  const chosen = fdState.selected ? fdNodeOf(fdState.selected) : null;
  let at = chosen ? (chosen.children ? chosen.end : chosen.end + 1) : survey.rows.length;
  if (!chosen) while (at > 0 && !fdType(survey.rows[at - 1]).base) at--;
  const lists = new Set(fdSheetMade("choices", ["list_name", "name", "label"]).rows.map(r => fdGet(fdSheet("choices"), r, fdListCol(fdSheet("choices")))));
  const rows = questions.map(q => {
    const row = [];
    let type = q.type;
    if (q.choices) {
      const list = fdUnique(`${q.name}_list`, lists);
      lists.add(list);
      type = `${q.type} ${list}`;
      const choices = fdSheet("choices");
      for (const c of q.choices) {
        const choice = [];
        fdPut(choices, choice, fdListCol(choices), list);
        fdPut(choices, choice, "name", c.name);
        fdPut(choices, choice, "label", c.label);
        choices.rows.push(choice);
      }
    }
    fdPut(survey, row, "type", type);
    fdPut(survey, row, "name", q.name);
    fdPut(survey, row, "label", q.label);
    if (q.hint) fdPut(survey, row, "hint", q.hint);
    if (q.required) fdPut(survey, row, "required", "yes");
    return row;
  });
  survey.rows.splice(at, 0, ...rows);
  fdChanged();
  const n = rows.length;
  // Named, and where: on a phone the questions are added out of view (ux review 2026-12-12).
  const names = questions.map(q => q.label || q.name).slice(0, 3);
  const named = n > names.length ? fdT("{0} and {1} more", names.join(", "), n - names.length)
    : new Intl.ListFormat(document.documentElement.lang || undefined, { type: "conjunction" }).format(names);
  // Each a whole sentence in the reader's language (ux review 2026-12-27: the joined one was half English).
  return [
    chosen ? fdT("Added after the question you chose: {0}.", named) : fdT("Added at the end of the form: {0}.", named),
    skipped === 1 ? fdT("1 question was left out, because the designer cannot add it.")
      : skipped ? fdT("{0} questions were left out, because the designer cannot add them.", skipped) : "",
    fdT("Check them before you save; Undo takes them out."),
  ].filter(Boolean).join(" ");
}

/** The helper's button, at the top of Add; a redraw makes a new panel, so it is attached again each time. */
function fdAttachHelper() {
  if (typeof asstHelpAttach !== "function" || fdState.published) return;
  const panel = $("fdTools");
  const anchor = document.createElement("div");
  anchor.className = "fdhelper";
  // After the line that says where a new question goes, which is where the helper's go too.
  const where = $("fdAddWhere");
  if (where) where.after(anchor); else panel.prepend(anchor);
  asstHelpAttach(anchor, {
    place: "form",
    context: fdHelperContext,
    apply: fdAddFromHelper,
    snapshot: () => JSON.stringify({ model: fdState.model, dirty: !!fdState.dirty }),
    restore: kept => {
      // The panel is not redrawn: the helper's box, and what it says, stay where the user is.
      const was = JSON.parse(kept);
      fdState.model = was.model;
      fdState.selected = null;
      fdChanged();
      // Back to a saved form is saved, not "Unsaved changes" (ux review 2026-12-12).
      if (!was.dirty) { fdState.dirty = false; fdDrawBar(); }
    },
  });
}

/** A labelled control in the Edit panel, with the hint under it. */
const fdField = (id, label, control, hint) => `<div class="stacked fdfield"><label for="${id}">${h(label)}</label>${
  hint && !/aria-describedby=/.test(control) ? control.replace(` id="${id}"`, ` id="${id}" aria-describedby="${id}Says"`) : control}${
  hint ? `<p class="hint" id="${id}Says">${hint}</p>` : ""}</div>`;

function fdDrawEdit() {
  const panel = $("fdPanel");
  const row = fdState.selected;
  const node = row ? fdNodeOf(row) : null;
  if (!node) {
    panel.innerHTML = `<h3 class="fdedithead" id="fdEditHead" tabindex="-1">Properties</h3>
      <p class="hint">Choose a question on the form to change it.</p>
      <p class="hint">The form's title, language and pages are under Settings, and its header and colours under Appearance.</p>`;
    return;
  }
  const survey = fdSheet("survey");
  const { base, list } = fdType(row);
  const get = name => fdGet(survey, row, name);
  const ro = fdState.published ? " disabled" : "";
  const isQuestion = node.kind === "question";
  const answers = isQuestion && !["note"].includes(base);
  const parts = [];

  const spec = isQuestion ? fdSpecOf(row) : null;
  const kin = spec?.family ? FD_TYPES.filter(t => t.family === spec.family) : [];
  parts.push(`<button type="button" class="linkbtn fdtocard" id="fdToCard">Back to the question in the form</button>`);
  parts.push(`<h3 class="fdedithead" id="fdEditHead" tabindex="-1">${h(fdRowWord(node))}</h3>`);
  // A grid's row is a single choice and the table draws nothing else (review 35); a grid is a table and nothing else.
  const gridRow = fdIsGrid(node.parent);
  const grid = fdIsGrid(node);
  if (kin.length > 1 && !fdState.published && !gridRow) {
    parts.push(fdField("fdTypePick", "Type", `<select id="fdTypePick">${kin.map(t =>
      `<option value="${h(t.key)}"${t === spec ? " selected" : ""}>${h(t.word)}</option>`).join("")}</select>`,
      "Only types that store an answer the same way, so nothing already written is lost."));
  }
  parts.push(fdField("fdLabel", base === "note" ? "Text" : "Label",
    `<textarea id="fdLabel" rows="2" data-fd-cell="label"${ro}>${h(get("label"))}</textarea>`));
  if (answers || !isQuestion) {
    parts.push(fdField("fdHint", "Hint", `<input type="text" id="fdHint" data-fd-cell="hint" value="${h(get("hint"))}"${ro}>`,
      "Shown under the label, in smaller type."));
  }
  parts.push(fdField("fdName", "Field name", `<input type="text" id="fdName" data-fd-cell="name" value="${h(get("name"))}" spellcheck="false" autocomplete="off" aria-describedby="fdNameSays"${ro}>`,
    isQuestion ? "The column its answer is stored in. It starts with a letter or _ and holds letters, digits, _, - and . — and it cannot change once the form is published."
      : "The name the form knows it by."));

  const pair = node.pair ? fdPairOf(row) : null;
  if (pair) parts.push(fdPairMarkup(pair));
  if (spec?.key === "address") parts.push(fdLocatorMarkup(get("bind::esri:parameters"), ro, node));
  if (list && !pair && (base === "select_one" || base === "select_multiple" || base === "rank")) parts.push(fdChoicesMarkup(list, ro));
  if (grid && fdListOf(row)) parts.push(fdChoicesMarkup(fdListOf(row), ro));
  if (base === "range") parts.push(fdRangeMarkup(get("parameters"), ro));

  if (answers && !["calculate", "hidden"].includes(base)) {
    const required = get("required").trim();
    const plain = !required || /^(yes|no|true|false|true\(\)|false\(\))$/i.test(required);
    parts.push(plain
      ? `<label class="check fdfield"><input type="checkbox" id="fdRequired"${/^(yes|true|true\(\))$/i.test(required) ? " checked" : ""}${ro}> <span>Required</span></label>`
      : fdField("fdRequiredRaw", "Required when", `<input type="text" id="fdRequiredRaw" data-fd-cell="required" value="${h(required)}" spellcheck="false"${ro}>`,
        "An expression: the answer is required while it is true."));
    const readOnly = fdGet(survey, row, fdCol(survey, "readonly") >= 0 && fdCol(survey, "read_only") < 0 ? "readonly" : "read_only");
    parts.push(`<label class="check fdfield"><input type="checkbox" id="fdReadOnly"${/^(yes|true|true\(\))$/i.test(readOnly.trim()) ? " checked" : ""}${ro}> <span>Read only</span></label>`);
    if (!pair) parts.push(fdField("fdDefault", "Default value", `<input type="text" id="fdDefault" data-fd-cell="default" value="${h(get("default"))}" spellcheck="false"${ro}>`,
      base === "select_one" || base === "select_multiple" ? "A choice's value, not its label."
        : base === "rank" ? "The choices' values in the order wanted, separated by commas, such as red,green,blue." : ""));
  }

  if (base === "calculate" || (base === "hidden" && get("calculation"))) {
    parts.push(fdField("fdCalc", "Calculation", `<textarea id="fdCalc" rows="3" data-fd-cell="calculation" spellcheck="false"${ro}>${h(get("calculation"))}</textarea>`,
      "An XLSForm expression, such as <code>${a} + ${b}</code>."));
  }

  const appearances = Object.entries(FD_APPEARANCES).filter(([, types]) => types.includes(base)).map(([a]) => a);
  const appearance = get("appearance").trim();
  if ((appearances.length || appearance) && !grid && !gridRow && !pair) {
    const known = !appearance || appearances.includes(appearance);
    parts.push(known
      ? fdField("fdAppearance", "Appearance", `<select id="fdAppearance" data-fd-cell="appearance"${ro}><option value="">Default</option>${appearances.map(a =>
        `<option value="${h(a)}"${a === appearance ? " selected" : ""}>${h(fdT(FD_APPEARANCE_WORDS[a] || a))} (${h(a)})</option>`).join("")}</select>`)
      : fdField("fdAppearance", "Appearance", `<input type="text" id="fdAppearance" data-fd-cell="appearance" value="${h(appearance)}" spellcheck="false"${ro}>`,
        "Written in the workbook; kept as it is."));
  }

  if (base === "begin repeat") {
    parts.push(fdField("fdRepeatCount", "Number of times", `<input type="text" id="fdRepeatCount" data-fd-cell="repeat_count" value="${h(get("repeat_count"))}" spellcheck="false"${ro}>`,
      "Empty lets the person add as many as they need; a number or an expression fixes it."));
  }

  if (answers && ["integer", "decimal", "range", "text"].includes(base)) parts.push(fdLimitsMarkup(row, base, ro));
  parts.push(fdRuleMarkup(row, ro));

  // The cells of this row the designer does not edit, said beside the question they belong to.
  const kept = survey.columns.map((c, i) => [String(c), String(row[i] ?? "")])
    .filter(([c, v]) => v && !fdEdits(c)
      // An Address's locator is edited above when it is all the cell says.
      && !(spec?.key === "address" && /^bind::esri:parameters$/i.test(c.trim()) && /^\s*geocode=[0-9a-f]{32}\s*$/i.test(v)));
  if (kept.length) {
    parts.push(`<div class="fdkept"><p class="hint"><b>Kept as written in the workbook:</b></p><dl>${kept.map(([c, v]) =>
      `<dt><code>${h(c)}</code></dt><dd>${h(v)}</dd>`).join("")}</dl></div>`);
  }
  panel.innerHTML = parts.join("");
  fdMarkFields();
}

/** A refusal's message in the panel's words: a reference the server could not resolve is a question that is gone. */
const fdPlain = message => String(message || "").replace(/\$\{(\w+)\} names no question in this form/g, "the question $1 is no longer in the form");

/** The control each refused column is edited in. */
const FD_CONTROL_OF = {
  name: "fdName", label: "fdLabel", hint: "fdHint", relevant: "fdRelevant", constraint: "fdConstraint",
  constraint_message: "fdConstraintMessage", calculation: "fdCalc", default: "fdDefault", appearance: "fdAppearance",
  parameters: "fdRange-start", required: "fdRequiredRaw", repeat_count: "fdRepeatCount", type: "fdTypePick",
};

/** What a refused column is called in the panel — the problem list speaks the panel's words, not the workbook's. */
const FD_COLUMN_WORDS = {
  name: "Field name", label: "Label", hint: "Hint", relevant: "Show this only when", constraint: "Validation",
  constraint_message: "Validation message", calculation: "Calculation", default: "Default value", appearance: "Appearance",
  parameters: "Scale", required: "Required", repeat_count: "Number of times", type: "Type", choice_filter: "Choice filter",
  list_name: "Choice list", form_id: "Layer name", form_title: "Form title", default_language: "Default language",
};

/**
 * The check's refusals for the chosen question, said at the control they are about: marked invalid, the message under it
 * and named by it. The rule builder and the limits have no single box, so their message goes under their fieldset.
 */
function fdMarkFields() {
  for (const old of document.querySelectorAll("#fdPanel .fdinvalid")) old.remove();
  for (const box of document.querySelectorAll('#fdPanel [aria-invalid="true"]')) {
    box.removeAttribute("aria-invalid");
    const described = (box.getAttribute("aria-describedby") || "").split(" ").filter(x => x && !x.endsWith("Err")).join(" ");
    if (described) box.setAttribute("aria-describedby", described); else box.removeAttribute("aria-describedby");
  }
  const row = fdState.selected;
  if (!row) return;
  const at = fdSheet("survey").rows.indexOf(row) + 2;
  const paired = fdNodeOf(row)?.pair;
  const mine = (fdState.check?.refusals || []).filter(r => String(r.sheet || "").toLowerCase() === "survey" && (r.row === at || (paired && r.row === at + 1)));
  for (const refusal of mine) {
    const column = fdBase(refusal.column);
    const control = $(FD_CONTROL_OF[column]) || (column === "relevant" ? document.querySelector("#fdPanel .fdrules")
      : column === "constraint" ? document.querySelector("#fdPanel .fdlimits") : null) || $("fdEditHead");
    if (!control) continue;
    const id = `${control.id || "fdField"}Err${column}`;
    const say = document.createElement("p");
    say.className = "bad-inline fdinvalid";
    say.id = id;
    say.textContent = fdPlain(refusal.message);
    (control.tagName === "FIELDSET" || control.id === "fdEditHead" ? control : control.closest(".fdfield") || control).append(say);
    if (/^(INPUT|TEXTAREA|SELECT)$/.test(control.tagName)) {
      control.setAttribute("aria-invalid", "true");
      control.setAttribute("aria-describedby", `${control.getAttribute("aria-describedby") || ""} ${id}`.trim());
    }
  }
}

function fdChoicesMarkup(list, ro) {
  const sheet = fdSheet("choices");
  const rows = fdChoices(list);
  const users = fdListUsers(list);
  return `<fieldset class="fdchoices"><legend>Choices</legend>
    ${users > 1 ? `<p class="hint">${h(`The list ${list} is shared by ${users} questions; a change here changes all of them.`)}</p>` : ""}
    <ol class="fdchoicelist">${rows.map((r, i) => `<li data-fd-choice="${i}">
      <label class="sr-only" for="fdChoiceLabel${i}">Choice ${i + 1} label</label>
      <input type="text" id="fdChoiceLabel${i}" data-fd-choice-cell="label" value="${h(fdGet(sheet, r, "label"))}" placeholder="Label"${ro}>
      <label class="sr-only" for="fdChoiceName${i}">Choice ${i + 1} value</label>
      <input type="text" id="fdChoiceName${i}" class="fdchoicename" data-fd-choice-cell="name" value="${h(fdGet(sheet, r, "name"))}" spellcheck="false" placeholder="Value"${ro}>
      ${ro ? "" : `<button type="button" class="ghost tiny fdicon" data-fd-choice-act="up" aria-label="Move choice ${i + 1} up"${i === 0 ? " disabled" : ""}>↑</button>
      <button type="button" class="ghost tiny fdicon" data-fd-choice-act="down" aria-label="Move choice ${i + 1} down"${i === rows.length - 1 ? " disabled" : ""}>↓</button>
      <button type="button" class="ghost tiny fdicon" data-fd-choice-act="delete" aria-label="Delete choice ${i + 1}"${rows.length === 1 ? " disabled" : ""}>✕</button>`}
    </li>`).join("")}</ol>
    ${ro ? "" : `<button type="button" id="fdChoiceAdd">Add a choice</button>`}
    <p class="hint">The label is what people see; the value is what is stored.</p>
  </fieldset>`;
}

/**
 * What a Location list is drawn from, said in its panel (ADR-362 §5.17). Changing the layer or the field is deleting the
 * question and adding it again: both are written into two rows' cells that have to agree.
 */
function fdPairMarkup(pair) {
  const where = fdGet(fdSheet("survey"), pair.location, "name");
  const title = fdState.layerTitles?.[pair.url];
  return `<div class="fdfield fdpair"><p class="hint">${h(fdT("The choices are the values of the field {0} in the layer {1}.", pair.field, title || pair.url))}</p>
    ${title ? `<p class="hint fdpath"><code translate="no">${h(pair.url)}</code></p>` : ""}
    <p class="hint">${h(fdT("The chosen feature's shape is the record's location, kept in the hidden question {0}. To use another layer or field, delete this question and add a new Location list.", where))}</p></div>`;
}

/**
 * The locator an Address searches with (ADR-362 §5.16): the organization's default, or one of the locators this author
 * may use, from /content/locators. A locator named in the workbook that is not among them is kept, by its id.
 */
function fdLocatorMarkup(parameters, ro, node) {
  const named = fdLocatorOf(parameters);
  let table = node?.parent;
  while (table && table.kind !== "repeat" && table.parent) table = table.parent;
  const where = table ? fdLocationIn(table) : null;
  const point = where && !where.pair && fdType(where.row).base === "geopoint"
    ? fdGet(fdSheet("survey"), where.row, "label") || fdGet(fdSheet("survey"), where.row, "name") : "";
  const fallback = fdState.defaultLocator ? fdT("The organization's default ({0})", fdState.defaultLocator) : fdT("The organization's default");
  const known = fdState.locators || [];
  const options = known.map(l => `<option value="${h(l.id)}"${l.id === named ? " selected" : ""} translate="no">${h(l.title || l.id)}</option>`);
  if (named && !known.some(l => l.id === named)) options.push(`<option value="${h(named)}" selected>${h(named)}</option>`);
  return fdField("fdLocator", "Locator", `<select id="fdLocator"${ro}><option value="">${h(fallback)}</option>${options.join("")}</select>`,
    fdState.locators === null ? "Reading the locators you can use…"
      : "Addresses are searched with this locator. Someone who cannot use it, or who is offline, types the address instead.")
    + (!named && fdState.defaultLocator ? `<p class="hint">${h(fdT("Now: {0}", fdState.defaultLocator))}</p>` : "")
    + (point ? `<p class="hint">${h(fdT("Choosing an address also sets the location question {0} while it is empty.", point))}</p>` : "");
}

/** The locators this author may use, read once when the designer opens; the Edit panel is drawn again when they arrive. */
async function fdReadLocators() {
  let found = [];
  try {
    found = ((await api("/content/locators"))?.locators || []).map(l => ({ id: String(l.id).toLowerCase(), title: l.title }));
  } catch { /* none to offer: the default stays, and a named one is kept by its id */ }
  // The default is the first locator portals/self gives this author, as the form gives it to whoever fills it in.
  let first = "";
  try {
    const self = await api("/sharing/rest/portals/self?f=json");
    first = String(self?.helperServices?.geocode?.[0]?.name || "");
  } catch { /* the default is then not named */ }
  // The layers' titles, so a Location list names its layer as the author knows it.
  let titles = {};
  try {
    for (const l of (await api("/admin/layers"))?.layers || []) {
      if (l.service && l.layerIndex !== undefined && l.layerIndex !== null) {
        titles[`/rest/services/${l.folder ? `${l.folder}/` : ""}${l.service}/FeatureServer/${l.layerIndex}`] = l.title || l.name;
      }
    }
  } catch { titles = {}; }
  if (!fdState) return;
  fdState.locators = found;
  fdState.defaultLocator = first;
  fdState.layerTitles = titles;
  if ($("fdLocator") && document.activeElement !== $("fdLocator")) {
    fdDrawEdit();
  }
}

/** The table a question added now would go into: the repeat it is inside, or the form itself. */
function fdTableForAdd() {
  const chosen = fdState.selected ? fdNodeOf(fdState.selected) : null;
  const after = fdState.addAfter && fdGridOf(chosen)?.row === fdState.addAfter ? fdGridOf(chosen) : null;
  let n = after ? after.parent : chosen ? (chosen.children ? chosen : chosen.parent) : null;
  while (n && n.kind !== "repeat" && n.parent) n = n.parent;
  return n && n.kind === "repeat" ? n : fdTree();
}

/** The location question a table already has, outside the repeats inside it, or null: one per table (ADR-287 §5.2). */
function fdLocationIn(table) {
  for (const child of table.children || []) {
    if (child.kind === "question" && (FD_LOCATION_TYPES.includes(fdType(child.row).base) || child.pair)) return child;
    if (child.kind === "group") { const found = fdLocationIn(child); if (found) return found; }
  }
  return null;
}

/**
 * Adding a Location list asks for its layer and field first (ADR-362 §5.17), in the tools' place: a feature layer of this
 * server, typed or chosen from the layers the author may list, and one of its text or whole-number fields.
 */
function fdDrawLocationList() {
  const panel = $("fdTools");
  const table = fdTableForAdd();
  const taken = fdLocationIn(table);
  fdState.ll = null;
  if (taken) {
    const words = fdGet(fdSheet("survey"), taken.row, "label") || fdGet(fdSheet("survey"), taken.row, "name");
    panel.innerHTML = `<h4 class="fdshelf" id="fdLlHead" tabindex="-1">Location list</h4>
      <p class="bad-inline" role="alert">${h(fdT("{0} is already this table's location, and a table has one. Delete it first to use a Location list here.", words))}</p>
      <div class="fdtypes"><button type="button" class="fdtype" id="fdLlCancel">Back to the question types</button></div>`;
    $("fdLlHead").focus();
    return;
  }
  panel.innerHTML = `<h4 class="fdshelf" id="fdLlHead" tabindex="-1">Location list</h4>
    <p class="hint">People choose a place from a layer's features. The value chosen is stored as text, and the feature's shape becomes the record's location.</p>
    ${fdField("fdLlLayer", "Layer", `<input type="text" id="fdLlLayer" list="fdLlLayers" spellcheck="false" autocomplete="off" placeholder="/rest/services/…/FeatureServer/0"><datalist id="fdLlLayers"></datalist>`,
      "The address of a feature layer on this server, ending in FeatureServer and the layer's number. Everyone who fills in the form must be able to read it.")}
    <div id="fdLlFieldBox"></div>
    <p class="hint" id="fdLlStatus" role="status"></p>
    <div class="fdtypes"><button type="button" class="fdtype" id="fdLlAdd" aria-disabled="true">Add the Location list</button>
      <button type="button" class="fdtype" id="fdLlCancel">Cancel</button></div>`;
  $("fdLlHead").focus();
  // The layers the author may list, offered under the box; an author who may not list them types an address.
  api("/admin/layers").then(answer => {
    const box = $("fdLlLayers");
    if (!box) return;
    box.innerHTML = ((answer && answer.layers) || []).filter(l => l.arcGisServable && l.service && l.geometryType && l.layerIndex !== undefined && l.layerIndex !== null)
      .map(l => `<option value="${h(`/rest/services/${l.folder ? `${l.folder}/` : ""}${l.service}/FeatureServer/${l.layerIndex}`)}" translate="no">${h(l.title || l.name)}</option>`).join("");
  }).catch(() => { /* typed instead */ });
}

// A layer address typed or pasted is read a moment after the last key, not only when the box is left (review 46).
let fdLlTimer = 0;
document.addEventListener("input", event => {
  if (event.target?.id !== "fdLlLayer") return;
  clearTimeout(fdLlTimer);
  if ($("fdLlStatus")) $("fdLlStatus").textContent = "";
  const typed = event.target.value;
  fdLlTimer = setTimeout(() => { if ($("fdLlLayer")?.value === typed) fdReadLocationLayer(typed); }, 400);
});

/** Reads the layer typed or chosen for a Location list: its shape and the fields whose values can be listed. */
async function fdReadLocationLayer(typed) {
  const say = text => { if ($("fdLlStatus")) $("fdLlStatus").textContent = text; };
  const fieldBox = $("fdLlFieldBox");
  fdState.ll = null;
  $("fdLlAdd")?.setAttribute("aria-disabled", "true");
  if (fieldBox) fieldBox.innerHTML = "";
  let path = String(typed || "").trim();
  try { const u = new URL(path, location.href); if (u.origin === location.origin) path = u.pathname; } catch { /* checked below */ }
  path = path.replace(/\/+$/, "");
  if (!path) { say(""); return; }
  if (!/^\/rest\/services\/.+\/FeatureServer\/\d+$/i.test(path)) {
    say(fdT("That is not the address of a feature layer on this server. It ends in FeatureServer and the layer's number."));
    return;
  }
  say(fdT("Reading the layer…"));
  let layer;
  try {
    layer = await api(`${path}?f=json`);
    if (layer?.error) throw new Error(layer.error.message || "");
  } catch (e) {
    say(fdT("The layer could not be read: {0}", e.message || String(e)));
    return;
  }
  if (($("fdLlLayer")?.value || "").trim() !== String(typed || "").trim()) return;
  const shapes = { esriGeometryPoint: "geopoint", esriGeometryPolyline: "geotrace", esriGeometryPolygon: "geoshape" };
  const location = shapes[layer?.geometryType];
  if (!location) {
    say(fdT("This layer has no points, lines or areas, so its features cannot give a location."));
    return;
  }
  const fields = (layer.fields || []).filter(f => /esriFieldType(String|SmallInteger|Integer|BigInteger)$/.test(f.type));
  if (!fields.length) {
    say(fdT("This layer has no text or whole-number field to list."));
    return;
  }
  fdState.ll = { url: path, location, fields };
  fieldBox.innerHTML = fdField("fdLlField", "Field to list", `<select id="fdLlField">${fields.map(f =>
    `<option value="${h(f.name)}">${h(f.alias && f.alias !== f.name ? `${f.alias} (${f.name})` : f.name)}</option>`).join("")}</select>`,
    "Its values are the choices, and the value chosen is the answer.");
  $("fdLlAdd")?.setAttribute("aria-disabled", "false");
  say(fdT("{0} fields can be listed.", fields.length));
}

/** Writes a Location list's two rows (ADR-362 §5.17) where Add puts a question, and returns its first row. */
function fdAddLocationList() {
  const ll = fdState.ll;
  const field = ll?.fields.find(f => f.name === $("fdLlField")?.value);
  if (!ll || !field) return null;
  const survey = fdSheet("survey");
  const row = fdAdd({ key: "locationlist", word: "Location list", type: "select_one" });
  const name = fdGet(survey, row, "name");
  const choices = fdSheetMade("choices", ["list_name", "name", "label"]);
  const column = fdListCol(choices);
  const list = fdUnique(`${name}_list`, new Set(choices.rows.map(r => fdGet(choices, r, column))));
  // search()'s list has one row naming the layer's field: its values are the choices' names and their labels (§5.23).
  const choice = [];
  fdPut(choices, choice, column, list);
  fdPut(choices, choice, "name", field.name);
  fdPut(choices, choice, "label", field.name);
  choices.rows.push(choice);
  fdPut(survey, row, "type", `select_one ${list}`);
  fdPut(survey, row, "appearance", `autocomplete search("${list}?url=${ll.url}&orderByFields=${field.name}")`);
  const where = [];
  fdPut(survey, where, "type", ll.location);
  fdPut(survey, where, "name", fdUnique(`${name}_location`, fdNames(null)));
  fdPut(survey, where, "label", fdT("Location"));
  fdPut(survey, where, "appearance", "hidden");
  fdPut(survey, where, "calculation", fdPairCalculation(ll.url, field.name, name, field.type === "esriFieldTypeString"));
  survey.rows.splice(survey.rows.indexOf(row) + 1, 0, where);
  fdState.ll = null;
  return row;
}

function fdRangeMarkup(parameters, ro) {
  const p = Object.fromEntries(String(parameters || "").split(/\s+/).filter(Boolean).map(x => x.split("=")));
  const box = (key, label) => `<div class="stacked"><label for="fdRange-${key}">${label}</label><input type="number" id="fdRange-${key}" data-fd-range="${key}" value="${h(p[key] ?? "")}"${ro}></div>`;
  return `<fieldset class="fdrange"><legend>Scale</legend><div class="fdrow3">${box("start", "From")}${box("end", "To")}${box("step", "Step")}</div></fieldset>`;
}

function fdLimitsMarkup(row, base, ro) {
  const survey = fdSheet("survey");
  const constraint = fdGet(survey, row, "constraint");
  // An Email or a Website says what it accepts; its expression is one link away, as a built rule's is (review 33).
  const spec = fdSpecOf(row);
  if (spec?.constraint && constraint.trim() === spec.constraint && !fdState.rawLimits.has(row)) {
    return `<fieldset class="fdlimits"><legend>Validation</legend><p class="hint">${h(spec.accepts)}</p>
      ${ro ? "" : `<button type="button" class="linkbtn" data-fd-raw="limits">Write it as an expression instead</button>`}</fieldset>`;
  }
  const limits = fdState.rawLimits.has(row) ? null : fdParseLimits(constraint, base);
  const message = fdField("fdConstraintMessage", "Message when it is not met",
    `<input type="text" id="fdConstraintMessage" data-fd-cell="constraint_message" value="${h(fdGet(survey, row, "constraint_message"))}"${ro}>`);
  if (!limits) {
    return `<fieldset class="fdlimits"><legend>Validation</legend>
      ${fdField("fdConstraint", "Accepted when", `<textarea id="fdConstraint" rows="2" data-fd-cell="constraint" spellcheck="false"${ro}>${h(constraint)}</textarea>`,
        "An XLSForm expression; <code>.</code> is this question's answer.")}${message}
      ${ro || !fdParseLimits(constraint, base) ? "" : `<button type="button" class="linkbtn" data-fd-builder="limits">Use the builder</button>`}</fieldset>`;
  }
  const inputs = base === "text"
    ? `<div class="stacked"><label for="fdLimitLength">Longest answer, in characters</label><input type="number" min="1" id="fdLimitLength" data-fd-limit="length" value="${h(limits.length)}"${ro}></div>`
    : `<div class="fdrow3"><div class="stacked"><label for="fdLimitMin">Smallest</label><input type="number" id="fdLimitMin" data-fd-limit="min" value="${h(limits.min)}"${ro}></div>
       <div class="stacked"><label for="fdLimitMax">Largest</label><input type="number" id="fdLimitMax" data-fd-limit="max" value="${h(limits.max)}"${ro}></div></div>`;
  return `<fieldset class="fdlimits"><legend>Validation</legend>${inputs}${message}
    ${ro ? "" : `<button type="button" class="linkbtn" data-fd-raw="limits">Write it as an expression instead</button>`}</fieldset>`;
}

function fdRuleMarkup(row, ro) {
  const survey = fdSheet("survey");
  const relevant = fdGet(survey, row, "relevant");
  const rule = fdState.rawRule.has(row) ? null : fdParseRule(relevant);
  const sources = fdRuleSources(row);
  if (!rule) {
    return `<fieldset class="fdrules"><legend>Show this only when</legend>
      ${fdField("fdRelevant", "Shown when", `<textarea id="fdRelevant" rows="2" data-fd-cell="relevant" spellcheck="false"${ro}>${h(relevant)}</textarea>`,
        "An XLSForm expression, such as <code>${damage} = 'yes'</code>. Empty shows it always.")}
      ${ro || !fdParseRule(relevant) ? "" : `<button type="button" class="linkbtn" data-fd-builder="rule">Use the builder</button>`}</fieldset>`;
  }
  const sourceLabel = n => fdGet(survey, n.row, "label") || fdGet(survey, n.row, "name");
  const line = (c, i) => {
    const source = sources.find(n => fdGet(survey, n.row, "name") === c.q);
    const t = source ? fdType(source.row) : { base: "text" };
    const kind = fdKindOf(t.base);
    const needsValue = !["answered", "empty"].includes(c.op);
    const choices = t.list && (kind === "choice" || kind === "multiple") ? fdChoices(t.list) : null;
    const value = !needsValue ? "" : choices
      ? `<select id="fdRuleV${i}" data-fd-rule="v" data-fd-at="${i}" aria-label="Value of condition ${i + 1}"${ro}>${choices.map(r => {
        const v = fdGet(fdSheet("choices"), r, "name");
        return `<option value="${h(v)}"${v === c.v ? " selected" : ""}>${h(fdGet(fdSheet("choices"), r, "label") || v)}</option>`;
      }).join("")}</select>`
      : `<input type="${kind === "number" ? "number" : "text"}" id="fdRuleV${i}" data-fd-rule="v" data-fd-at="${i}" value="${h(c.v)}" aria-label="Value of condition ${i + 1}"${ro}>`;
    return `<li class="fdruleline">
      <select data-fd-rule="q" data-fd-at="${i}" aria-label="Question of condition ${i + 1}"${ro}>${sources.map(n => {
        const name = fdGet(survey, n.row, "name");
        return `<option value="${h(name)}"${name === c.q ? " selected" : ""}>${h(sourceLabel(n))}</option>`;
      }).join("")}${source ? "" : `<option value="${h(c.q)}" selected>${h(c.q)} (${fdNames(null).has(c.q) ? "comes after this question" : "deleted"})</option>`}</select>
      <select data-fd-rule="op" data-fd-at="${i}" aria-label="Comparison of condition ${i + 1}"${ro}>${FD_OPERATORS[kind].map(([v, w]) =>
        `<option value="${h(v)}"${v === c.op ? " selected" : ""}>${h(w)}</option>`).join("")}</select>
      ${value}
      ${ro ? "" : `<button type="button" class="ghost tiny fdicon" data-fd-rule-del="${i}" aria-label="Remove condition ${i + 1}">✕</button>`}
    </li>`;
  };
  return `<fieldset class="fdrules"><legend>Show this only when</legend>
    ${rule.conditions.length > 1 ? `<div class="fdrulejoin"><label for="fdRuleAll">Conditions that must hold</label>
      <select id="fdRuleAll"${ro}><option value="all"${rule.all ? " selected" : ""}>All of them</option><option value="any"${rule.all ? "" : " selected"}>Any of them</option></select></div>` : ""}
    ${rule.conditions.length ? `<ol class="fdrulelist">${rule.conditions.map(line).join("")}</ol>`
      : `<p class="hint">Always shown.</p>`}
    ${ro ? "" : sources.length ? `<button type="button" id="fdRuleAdd">Add a condition</button>`
      : `<p class="hint">A rule asks about a question before this one; there is none yet.</p>`}
    ${ro ? "" : `<button type="button" class="linkbtn" data-fd-raw="rule">Write it as an expression instead</button>`}
  </fieldset>`;
}

/** The conditions as the builder shows them now, read from its controls. */
function fdRuleFromControls() {
  const conditions = [];
  for (const q of document.querySelectorAll('#fdPanel [data-fd-rule="q"]')) {
    const i = q.dataset.fdAt;
    const op = document.querySelector(`#fdPanel [data-fd-rule="op"][data-fd-at="${i}"]`)?.value || "answered";
    const v = document.querySelector(`#fdPanel [data-fd-rule="v"][data-fd-at="${i}"]`)?.value ?? "";
    conditions.push({ q: q.value, op, v });
  }
  return { all: ($("fdRuleAll")?.value || "all") === "all", conditions };
}

function fdWriteRule(rule) {
  const text = rule.conditions.map(fdConditionText).join(rule.all ? " and " : " or ");
  fdPut(fdSheet("survey"), fdState.selected, "relevant", text);
}

/** The default language: one of the languages the form's label columns name, or typed when it names none. */
function fdLanguageField(current, ro) {
  const named = [...new Set(fdSheet("survey").columns.map(c => String(c).trim()).filter(c => /^label::/i.test(c)).map(c => c.slice(7)))];
  const hint = "A Turkish form's buttons are in Turkish.";
  if (!named.length) {
    return fdField("fdSetLanguage", "Default language", `<input type="text" id="fdSetLanguage" data-fd-setting="default_language" value="${h(current)}" spellcheck="false"${ro}>`,
      `As the workbook writes it, such as <code>Türkçe (tr)</code>. ${hint}`);
  }
  const options = named.includes(current) || !current ? named : [current, ...named];
  return fdField("fdSetLanguage", "Default language", `<select id="fdSetLanguage" data-fd-setting-select="default_language"${ro}>
    <option value="">None</option>${options.map(l => `<option value="${h(l)}"${l === current ? " selected" : ""}>${h(l)}</option>`).join("")}</select>`,
    `The languages this form's labels are written in. ${hint}`);
}

function fdDrawSettings() {
  const panel = $("fdTools");
  panel.setAttribute("aria-labelledby", "fdTab-settings");
  const settings = fdSheet("settings");
  const row = settings.rows[0];
  const get = name => fdGet(settings, row, name);
  const ro = fdState.published ? " disabled" : "";
  panel.innerHTML = `
    ${fdField("fdSetTitle", "Form title", `<input type="text" id="fdSetTitle" data-fd-setting="form_title" value="${h(get("form_title"))}"${ro}>`,
      "Shown at the top of the form. The item keeps its own title, changed on its page.")}
    ${fdField("fdSetId", "Layer name", `<input type="text" id="fdSetId" data-fd-setting="form_id" value="${h(get("form_id"))}" spellcheck="false"${ro}>`,
      "XLSForm's <code>form_id</code>: the name of the layer its answers go to. Empty names it after the item's title.")}
    ${fdField("fdSetVersion", "Version", `<input type="text" id="fdSetVersion" data-fd-setting="version" value="${h(get("version"))}" spellcheck="false"${ro}>`,
      "Recorded with every answer, so a change of form can be told apart in the results.")}
    ${fdLanguageField(get("default_language"), ro)}
    <label class="check fdfield"><input type="checkbox" id="fdSetPages"${/(^|\s)pages(\s|$)/.test(get("style")) ? " checked" : ""}${ro}>
      <span>Show each group as its own page</span></label>
    ${fdField("fdSetInstance", "Record name", `<input type="text" id="fdSetInstance" data-fd-setting="instance_name" value="${h(get("instance_name"))}" spellcheck="false"${ro}>`,
      "XLSForm's <code>instance_name</code>: an expression naming each record in the outbox, such as <code>concat(${building}, ' ', ${floor})</code>.")}
    ${fdField("fdSetBasemap", "Map ground", `<select id="fdSetBasemap" data-fd-setting-select="graticula:basemap"${ro}>${
      [["", "OpenStreetMap (default)"], ["topo", "OpenTopoMap, with contours"], ["none", "No ground, just the points"]]
        .map(([value, words]) => `<option value="${value}"${value === get("graticula:basemap").toLowerCase() ? " selected" : ""}>${h(words)}</option>`).join("")}</select>`,
      "What lies under the map of a location question. Stored as <code>graticula:basemap</code>.")}
    ${fdField("fdSetThanks", "Thank-you message", `<textarea id="fdSetThanks" data-fd-setting="graticula:thank_you" rows="4"${ro}>${h(get("graticula:thank_you"))}</textarea>
      <span class="fdThanksLinks"><button type="button" class="quiet" id="fdThanksView"${ro}>${h("Insert “Open your answer”")}</button>
      <button type="button" class="quiet" id="fdThanksEdit"${ro}>${h("Insert “Change your answer”")}</button></span>`,
      "Shown after an answer is sent, instead of the page's own sentence. Addresses become links. {viewAnswer} and {editAnswer} become the links “Open your answer” and “Change your answer”, shown only to someone who can open that answer: the form's owner, an administrator, or the member whose Inbox holds it. Stored as <code>graticula:thank_you</code>.")}
    ${fdField("fdSetRedirect", "After submitting, go to", `<input type="url" id="fdSetRedirect" data-fd-setting="graticula:redirect" value="${h(get("graticula:redirect"))}" spellcheck="false" placeholder="https://"${ro}>`,
      "An <code>https://</code> or <code>http://</code> address. The person is told first, and may stay. Stored as <code>graticula:redirect</code>.")}
    ${fdField("fdSetReload", "Start a new form after submitting, in seconds", `<input type="number" id="fdSetReload" data-fd-setting="graticula:auto_reload" min="0" max="300" step="1" inputmode="numeric" value="${h(get("graticula:auto_reload"))}"${ro}>`,
      "Empty: the person starts the next form. 0 starts it at once. Not used with an address above. Stored as <code>graticula:auto_reload</code>.")}
    <p class="hint">${h("The header, description, footer and colours are under Appearance.")}</p>`;
}

/** Survey123's Appearance panel as its own tab (twenty-fifth review: last in Settings, it was 1,290 px down). */
function fdDrawAppearance() {
  const panel = $("fdTools");
  panel.setAttribute("aria-labelledby", "fdTab-appearance");
  const settings = fdSheet("settings");
  const row = settings.rows[0];
  panel.innerHTML = fdAppearance(name => fdGet(settings, row, name), fdState.published ? " disabled" : "");
  fdSayContrast();
  fdFillThemeSources();
}

/**
 * ADR-362 §5.1: the form's appearance, as Survey123's Appearance panel and its header, description and footer
 * elements — kept in the settings sheet's graticula: columns, where the thank-you and the redirect already are.
 */
function fdAppearance(get, ro) {
  const colour = (id, column, label, hint, pick) => {
    const value = get(column);
    return `<div class="stacked fdfield"><label for="${id}">${h(label)}</label>
      <span class="fdColour"><input type="text" id="${id}" data-fd-setting="${column}" value="${h(value)}" spellcheck="false" placeholder="#rrggbb" maxlength="7" aria-describedby="${id}Says"${ro}>
      <input type="color" data-fd-colour-for="${id}" value="${/^#[0-9a-f]{6}$/i.test(value) ? h(value.toLowerCase()) : "#ffffff"}" aria-label="${h(pick)}"${ro}></span>
      <p class="hint" id="${id}Says">${hint}</p></div>`;
  };
  return `<div class="fdGroup">
    ${fdThemeGallery(get, ro)}
    ${fdField("fdSetDescription", "Description", `<textarea id="fdSetDescription" data-fd-setting="graticula:description" rows="3"${ro}>${h(get("graticula:description"))}</textarea>`,
      "Shown above the questions. A blank line starts a new paragraph; web addresses become links. Stored as <code>graticula:description</code>.")}
    ${fdField("fdSetFooter", "Footer", `<textarea id="fdSetFooter" data-fd-setting="graticula:footer" rows="2"${ro}>${h(get("graticula:footer"))}</textarea>`,
      "Shown below the Submit button. Stored as <code>graticula:footer</code>.")}
    <div class="stacked fdfield"><label for="fdSetHeaderImage">${h("Header picture")}</label>
      <input type="text" id="fdSetHeaderImage" data-fd-setting="graticula:header_image" value="${h(get("graticula:header_image"))}" spellcheck="false" aria-describedby="fdSetHeaderImageSays fdSetHeaderStatus"${ro}>
      <span class="fdUpload"><input type="file" id="fdSetHeaderFile" class="fdFileInput" accept=".png,.jpg,.jpeg,.gif,.webp,.svg,.bmp"${ro}><label for="fdSetHeaderFile" class="button quiet">${h("Upload a picture")}</label></span>
      <p class="hint" id="fdSetHeaderImageSays">${h("Shown above the title. The name of a picture uploaded with the form; uploading one here fills it in.")}</p>
      <p class="hint" id="fdSetHeaderStatus" role="status" aria-live="polite"></p></div>
    ${colour("fdSetHeaderColour", "graticula:header_color", "Header colour", "Behind the title. Empty: the page's own.", "Pick the header colour")}
    ${colour("fdSetHeaderText", "graticula:header_text_color", "Header text colour", "The title's colour. A warning below says when it is hard to read on the header.", "Pick the header text colour")}
    ${colour("fdSetAccent", "graticula:accent_color", "Button colour", "The Submit button and links. Button text is white.", "Pick the button colour")}
    ${colour("fdSetPage", "graticula:page_color", "Page colour", "Around the form. In dark mode the page and the buttons take the dark theme's colours; the header keeps its own.", "Pick the page colour")}
    <div class="stacked fdfield"><label for="fdSetPageImage">${h("Page picture")}</label>
      <input type="text" id="fdSetPageImage" data-fd-setting="graticula:page_image" value="${h(get("graticula:page_image"))}" spellcheck="false" aria-describedby="fdSetPageImageSays fdSetPageStatus"${ro}>
      <span class="fdUpload"><input type="file" id="fdSetPageFile" class="fdFileInput" accept=".png,.jpg,.jpeg,.gif,.webp,.svg,.bmp"${ro}><label for="fdSetPageFile" class="button quiet">${h("Upload a picture")}</label></span>
      <p class="hint" id="fdSetPageImageSays">${h("Behind the page around the form, covering it. Not in dark mode. The name of a picture uploaded with the form; uploading one here fills it in.")}</p>
      <p class="hint" id="fdSetPageStatus" role="status" aria-live="polite"></p></div>
    ${colour("fdSetInput", "graticula:input_color", "Answer box colour", "Behind what people type, and in the lists they choose from. Empty: the page's own.", "Pick the answer box colour")}
    ${colour("fdSetInputText", "graticula:input_text_color", "Answer text colour", "What people type. A warning below says when it is hard to read in its box.", "Pick the answer text colour")}
    <p class="hint fdContrast" id="fdSetContrast" role="status" aria-live="polite"></p>
  </div>`;
}

/**
 * ADR-362 §5.26: Survey123's theme gallery, as a row of themes above the colours. Each sets the four colours at once and
 * is held to the checks fdSayContrast says (header 4.5:1, white on the button 4.5:1, links and the footer's grey on the
 * page 4.5:1), measured when they were chosen. Default empties the four, so the page draws its own.
 */
const FD_THEMES = [
  ["default", "Default", ["", "", "", ""]],
  ["harbour", "Harbour", ["#1d3557", "#ffffff", "#1d5fa8", "#f1f5f9"]],
  ["forest", "Forest", ["#2d5a3d", "#ffffff", "#2f6b45", "#f2f6f1"]],
  ["sand", "Sand", ["#f3e9d2", "#3d2f1a", "#8a4b12", "#fbf8f1"]],
  ["slate", "Slate", ["#334155", "#ffffff", "#3b4f6b", "#f5f6f8"]],
  ["berry", "Berry", ["#6d1f45", "#ffffff", "#8c2558", "#fbf5f8"]],
  ["sunrise", "Sunrise", ["#c2410c", "#ffffff", "#b23c0a", "#fff8f3"]],
];
const FD_THEME_BOXES = ["fdSetHeaderColour", "fdSetHeaderText", "fdSetAccent", "fdSetPage"];

/** The gallery, with the theme the four colours now make checked — none when they were set by hand. */
function fdThemeGallery(get, ro) {
  const now = ["graticula:header_color", "graticula:header_text_color", "graticula:accent_color", "graticula:page_color"]
    .map(c => String(get(c) || "").trim().toLowerCase());
  // Colours that match no theme are the form's own, kept as Custom: a theme chosen by a stray arrow key replaced them
  // with nothing to go back to (ux review 58). Custom is the group's checked stop then, and choosing it brings them back.
  const matched = FD_THEMES.some(([, , colours]) => colours.every((c, i) => c === now[i]));
  fdState.themeCustom = matched ? null : now;
  return `<fieldset class="fdThemes"><legend>${h("Theme")}</legend>
    <div class="fdThemeRow">${FD_THEMES.map(([key, name, colours]) =>
      fdThemeTile(key, name, colours, colours.every((c, i) => c === now[i]), ro)).join("")}${
      fdThemeTile("custom", "Custom", now, !matched, ro, matched)}</div>
    <p class="hint">${h("A theme sets the four colours below; change any of them after.")}</p>
  </fieldset>
  <div class="stacked fdfield"><label for="fdThemeFrom">${h("Copy the colours of another form")}</label>
    <span class="fdThemeCopy"><select id="fdThemeFrom"${ro}><option value="">${h("Choose a form")}</option></select>
    <button type="button" class="quiet" id="fdThemeCopy"${ro}>${h("Copy colours")}</button></span>
    <p class="hint" id="fdThemeFromSays" role="status" aria-live="polite"></p></div>`;
}

/** One tile of the gallery: its radio, a swatch of page, header and button, and its name. */
function fdThemeTile(key, name, colours, checked, ro, hidden = false) {
  const [header, ink, accent, page] = colours;
  return `<label class="fdTheme${key === "custom" ? " fdThemeCustom" : ""}"${hidden ? " hidden" : ""}><input type="radio" name="fdTheme" value="${key}" data-fd-theme="${key}"${checked ? " checked" : ""}${ro}>
    <span class="fdThemeSwatch" aria-hidden="true" style="background:${page || "var(--surface, #fff)"}">
      <span style="background:${header || "var(--surface, #fff)"};color:${ink || "inherit"}" translate="no">Aa</span>
      <span style="background:${accent || "var(--accent, #1565d8)"}"></span></span>
    <span>${h(name)}</span></label>`;
}

/** Shows the Custom tile with the colours now in the boxes, checked, when they match no theme. */
function fdKeepCustom(now) {
  const tile = document.querySelector(".fdThemeCustom");
  if (!tile) return;
  fdState.themeCustom = now;
  const [header, ink, accent, page] = now;
  const swatch = tile.querySelector(".fdThemeSwatch");
  swatch.style.background = page || "var(--surface, #fff)";
  swatch.children[0].style.background = header || "var(--surface, #fff)";
  swatch.children[0].style.color = ink || "inherit";
  swatch.children[1].style.background = accent || "var(--accent, #1565d8)";
  tile.hidden = false;
  tile.querySelector("input").checked = true;
}

/** Writes four colours into their boxes, each as typed, so the settings, the pickers and the contrast follow. */
let fdApplyingTheme = false;
function fdApplyTheme(colours) {
  fdApplyingTheme = true;
  try {
    FD_THEME_BOXES.forEach((id, i) => {
      const box = $(id);
      if (!box) return;
      box.value = colours[i] || "";
      box.dispatchEvent(new Event("input", { bubbles: true }));
    });
  } finally { fdApplyingTheme = false; }
  // The four written, the gallery says what they make: a theme, or Custom when they were copied from elsewhere.
  const now = FD_THEME_BOXES.map(id => ($(id)?.value || "").trim().toLowerCase());
  const match = FD_THEMES.find(([, , c]) => c.every((v, i) => v === now[i]));
  if (match) document.querySelectorAll("[data-fd-theme]").forEach(r => { r.checked = r.dataset.fdTheme === match[0]; });
  else fdKeepCustom(now);
}

/** The reader's other published forms, for the copy list: the gallery's list, asked once a drawing. */
async function fdFillThemeSources() {
  const select = $("fdThemeFrom");
  if (!select || select.dataset.filled) return;
  select.dataset.filled = "1";
  try {
    const answer = await api("/content/documents");
    (answer?.documents || [])
      // Only a published form has colours its page draws (ux review 58).
      .filter(d => d.kind === "form" && d.url && d.id !== fdState?.id)
      .sort((x, y) => String(x.title || "").localeCompare(String(y.title || ""), undefined, { sensitivity: "base" }))
      .forEach(d => {
        const option = document.createElement("option");
        option.value = d.id;
        option.textContent = d.title || d.id;
        option.setAttribute("translate", "no");
        select.appendChild(option);
      });
  } catch { /* the list stays with its one choice, and Copy says why when pressed */ }
}

/** Copies the four colours a published form shows: what its page draws, not its workbook. */
async function fdCopyTheme() {
  const id = $("fdThemeFrom").value;
  const says = $("fdThemeFromSays");
  says.textContent = "";
  if (!id) { says.textContent = "Choose the form whose colours to copy."; $("fdThemeFrom").focus(); return; }
  try {
    const form = await api(`/forms/${encodeURIComponent(id)}/form.json`);
    // The page's form is under form: form.json is { id, title, form, publication, … } (ux review 58).
    const a = form?.form?.appearance || {};
    const colours = [a.headerColor, a.headerTextColor, a.accentColor, a.pageColor].map(c => c || "");
    if (colours.every(c => !c)) { says.textContent = "That form uses the page's own colours, so there is nothing to copy."; return; }
    fdApplyTheme(colours);
    says.textContent = "Colours copied. Save to keep them.";
  } catch {
    says.textContent = "That form's colours could not be read. It may not be published yet.";
  }
}

/** The WCAG contrast of two #rrggbb colours. */
function fdContrast(a, b) {
  const lum = c => [1, 3, 5].map(i => parseInt(c.slice(i, i + 2), 16) / 255)
    .map(v => v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4)
    .reduce((sum, v, i) => sum + v * [0.2126, 0.7152, 0.0722][i], 0);
  const [x, y] = [lum(a), lum(b)];
  return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05);
}

/**
 * Says, under the colours, which pair is hard to read — the server's check says the same, but the designer shows only
 * what it refuses, and a theme hard to read is allowed (ADR-362 §5.1).
 */
function fdSayContrast() {
  const box = $("fdSetContrast");
  if (!box) return;
  const ok = v => /^#[0-9a-f]{6}$/i.test(v);
  const header = $("fdSetHeaderColour").value, ink = $("fdSetHeaderText").value, accent = $("fdSetAccent").value, page = $("fdSetPage").value;
  const input = $("fdSetInput")?.value || "", inputInk = $("fdSetInputText")?.value || "";
  const said = [];
  for (const [value, sentence] of [[header, "Write the header colour as #rrggbb, such as #1565d8."],
    [ink, "Write the header text colour as #rrggbb, such as #ffffff."], [accent, "Write the button colour as #rrggbb, such as #1565d8."],
    [page, "Write the page colour as #rrggbb, such as #f4f6f8."], [input, "Write the answer box colour as #rrggbb, such as #ffffff."],
    [inputInk, "Write the answer text colour as #rrggbb, such as #101826."]]) {
    if (value.trim() && !ok(value.trim())) said.push(sentence);
  }
  if ((ok(header) || ok(ink)) && fdContrast(ok(header) ? header : "#ffffff", ok(ink) ? ink : "#101826") < 4.5) {
    said.push(`The header's text is hard to read on its colour: their contrast is ${fdContrast(ok(header) ? header : "#ffffff", ok(ink) ? ink : "#101826").toFixed(1)}:1, and 4.5:1 is the least that reads well.`);
  }
  if (ok(accent) && fdContrast(accent, "#ffffff") < 4.5) {
    said.push(`White text is hard to read on the button colour: their contrast is ${fdContrast(accent, "#ffffff").toFixed(1)}:1, and 4.5:1 is the least that reads well.`);
  }
  if (ok(accent) && fdContrast(accent, ok(page) ? page : "#ffffff") < 4.5) {
    said.push(`Links are hard to read on the page colour: their contrast is ${fdContrast(accent, ok(page) ? page : "#ffffff").toFixed(1)}:1, and 4.5:1 is the least that reads well.`);
  }
  // 3: the footer is written in the page's muted grey (#566275, fill.css), which a mid-tone page colour can swallow.
  if (ok(page) && fdContrast("#566275", page) < 4.5) {
    said.push(`The footer's grey text is hard to read on the page colour: their contrast is ${fdContrast("#566275", page).toFixed(1)}:1, and 4.5:1 is the least that reads well.`);
  }
  if (ok(input) || ok(inputInk)) {
    const pair = fdContrast(ok(input) ? input : "#ffffff", ok(inputInk) ? inputInk : "#101826");
    if (pair < 4.5) said.push(`Answers are hard to read in their boxes: their contrast is ${pair.toFixed(1)}:1, and 4.5:1 is the least that reads well.`);
    // fill.css draws a box's example text in the answer colour mixed 70:30 with the box's (ux review 61).
    const back = ok(input) ? input : "#ffffff", fore = ok(inputInk) ? inputInk : "#101826";
    const mix = "#" + [1, 3, 5].map(i => Math.round(parseInt(fore.slice(i, i + 2), 16) * 0.7 + parseInt(back.slice(i, i + 2), 16) * 0.3)
      .toString(16).padStart(2, "0")).join("");
    const faint = fdContrast(back, mix);
    if (pair >= 4.5 && faint < 4.5) said.push(`The example text in the answer boxes is hard to read: its contrast is ${faint.toFixed(1)}:1, and 4.5:1 is the least that reads well.`);
  }
  // One node per sentence: the page's translator matches each whole.
  box.replaceChildren(...said.flatMap((x, i) => { const sp = document.createElement("span"); sp.textContent = x; return i ? [" ", sp] : [sp]; }));
  box.classList.toggle("warn", said.length > 0);
}

/** Uploads a picture as one of the form item's resources under media/, where its other pictures are, and names it. */
async function fdUploadHeaderPicture(input, boxId = "fdSetHeaderImage", statusId = "fdSetHeaderStatus") {
  const file = input.files && input.files[0];
  const status = $(statusId);
  if (!file || !fdState) return;
  const clean = file.name.replace(/[\\/:?#%\s]/g, "_");
  const dot = clean.lastIndexOf(".");
  // A new name each time: replacing a file the published form shows would change it before Save and Publish.
  const name = `${dot > 0 ? clean.slice(0, dot) : clean}-${Date.now().toString(36)}${dot > 0 ? clean.slice(dot) : ""}`;
  status.textContent = `Uploading ${name}…`;
  try {
    const item = await api(`/sharing/rest/content/items/${encodeURIComponent(fdState.id)}?f=json`);
    const body = new FormData();
    body.append("f", "json");
    body.append("resourcesPrefix", "media");
    body.append("file", file, name);
    const path = op => `/sharing/rest/content/users/${encodeURIComponent(item.owner)}/items/${encodeURIComponent(fdState.id)}/${op}`;
    await api(path("addResources"), { method: "POST", body });
    const box = $(boxId);
    box.value = name;
    box.dispatchEvent(new Event("input", { bubbles: true }));
    // One whole sentence each, for the page's translator.
    status.textContent = boxId === "fdSetPageImage" ? `The picture ${name} is uploaded and used behind the page.`
      : `The picture ${name} is uploaded and used as the header picture.`;
  } catch (e) {
    status.textContent = `The picture could not be uploaded: ${e.message || e}`;
  } finally {
    input.value = "";
  }
}

/**
 * Says when the picture named in a box is not among the form's files (ux review 61): the form would show nothing, and
 * nothing said so. Asked once the typing stops.
 */
function fdCheckPicture(box) {
  const status = $(box.id === "fdSetPageImage" ? "fdSetPageStatus" : "fdSetHeaderStatus");
  clearTimeout(box._fdPictureTimer);
  const name = box.value.trim();
  if (!name || !fdState?.id) {
    // An empty box names no picture: nothing is wrong with it (ux review 63).
    if (status) { status.textContent = ""; status.classList.remove("warn"); }
    box.removeAttribute("aria-invalid");
    return;
  }
  box._fdPictureTimer = setTimeout(async () => {
    let found = true;
    try {
      const response = await fetch(`/sharing/rest/content/items/${encodeURIComponent(fdState.id)}/resources/media/${encodeURIComponent(name)}`,
        { credentials: "same-origin", cache: "no-store" });
      found = response.ok || (response.status !== 404 && response.status !== 400);
    } catch (e) { return; }
    if (box.value.trim() !== name || !status) return;
    status.textContent = found ? "" : `No picture named ${name} is uploaded with this form.`;
    // Said as the problem it is, as the contrast warnings are, and on the box (ux review 62).
    status.classList.toggle("warn", !found);
    if (found) box.removeAttribute("aria-invalid"); else box.setAttribute("aria-invalid", "true");
  }, 600);
}

// ------------------------------------------------------------------------------------------------- check and preview

function fdScheduleCheck(delay) {
  clearTimeout(fdState.checkTimer);
  fdState.checkTimer = setTimeout(fdRunCheck, delay);
}

/** Checks the model as it stands, through the server's own check; the answer feeds the problem list and the preview. */
async function fdRunCheck() {
  const state = fdState;
  const ticket = ++state.checking;
  let check;
  try {
    check = await api(`/admin/forms/${encodeURIComponent(state.id)}/check`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ model: state.model }),
    });
  } catch (e) {
    check = { accepted: false, refusals: e.body?.refusals || [{ message: e.message || String(e) }], notices: [] };
  }
  if (fdState !== state || ticket !== state.checking) return;
  check = { accepted: !!check?.accepted, refusals: check?.refusals || [], notices: check?.notices || [], form: check?.form || null };
  const before = state.check ? state.check.refusals.length : 0;
  state.check = check;
  if (check.accepted && check.form) state.lastForm = check.form;
  fdDrawProblems();
  fdDrawCanvas();
  if (state.selected) fdMarkFields();
  const now = check.refusals.length;
  if (now !== before && state.announced !== now) {
    state.announced = now;
    fdSay(now ? `${now === 1 ? "One thing needs" : `${now} things need`} changing before the form can be saved; listed above the form.`
      : before ? "The form passes its check." : $("fdSays").textContent);
  }
  fdSendPreview();
  $("fdPreviewSays").textContent = check.accepted ? "Up to date with your changes."
    : `Showing the last version that passed the check: ${check.refusals.length} ${check.refusals.length === 1 ? "thing needs" : "things need"} changing.`;
}

/** The check's refusals as a list, each with a way to the question it is about. */
function fdDrawProblems() {
  const box = $("fdProblems");
  const refusals = fdState.check?.refusals || [];
  box.hidden = !refusals.length;
  if (!refusals.length) { box.innerHTML = ""; return; }
  const rows = fdSheet("survey").rows;
  box.innerHTML = `<h3>${refusals.length === 1 ? "One thing needs changing" : `${refusals.length} things need changing`} before this form can be saved</h3>
    <ul>${refusals.map(r => {
      const row = String(r.sheet || "").toLowerCase() === "survey" && r.row >= 2 ? rows[r.row - 2] : null;
      const name = row ? fdGet(fdSheet("survey"), row, "label") || fdGet(fdSheet("survey"), row, "name") : null;
      const column = r.column ? FD_COLUMN_WORDS[fdBase(r.column)] : null;
      return `<li>${name ? `<button type="button" class="linkbtn" data-fd-goto="${fdKey(row)}">${h(name)}</button>: ` : r.sheet ? `${h(r.sheet)}${r.row ? ` row ${r.row}` : ""}: ` : ""}${
        column ? `${h(column)} — ` : r.column ? `<code>${h(r.column)}</code> — ` : ""}${h(fdPlain(r.message))}</li>`;
    }).join("")}</ul>`;
}

function fdShowPreview() {
  const frame = $("fdPreviewFrame");
  if (!frame.dataset.escape) {
    // The phone is the same origin: a key pressed in it never reaches the dialog, so Escape is listened for there too.
    frame.dataset.escape = "1";
    frame.addEventListener("load", () => frame.contentWindow?.addEventListener("keydown", event => {
      if (event.key !== "Escape" || !$("fdPreviewDialog").open) return;
      $("fdPreviewDialog").close();
      $("fdPreviewOpen").focus();
    }));
  }
  if (!frame.getAttribute("src")) frame.setAttribute("src", "/forms/preview");
  fdSendPreview();
}

function fdSendPreview() {
  const frame = $("fdPreviewFrame");
  if (!fdState?.previewReady || !fdState.lastForm || !frame.contentWindow) return;
  const settings = fdSheet("settings");
  frame.contentWindow.postMessage({
    type: "graticula-form-preview",
    itemId: fdState.id,
    title: fdGet(settings, settings.rows[0], "form_title") || fdState.title,
    form: fdState.lastForm,
  }, location.origin);
}

window.addEventListener("message", event => {
  if (event.origin !== location.origin || !fdState) return;
  if (event.source !== $("fdPreviewFrame")?.contentWindow) return;
  if (event.data?.type === "graticula-form-preview-ready") { fdState.previewReady = true; fdSendPreview(); }
  if (event.data?.type === "graticula-form-preview-drawn") $("fdPreviewFrame").dataset.drawn = String(Date.now());
});

// ----------------------------------------------------------------------------------------------------- saving

async function fdSave() {
  const state = fdState;
  const button = $("fdSave");
  button.disabled = true;
  fdSay("Saving…");
  const body = JSON.stringify(state.model);
  const now = () => api(`/admin/forms/${encodeURIComponent(state.id)}`);
  try {
    // Two people, or two tabs: the second to save is told before the first one's work is written over.
    if (!state.over && !window.GraticulaDashboard.same((await now()).model, state.read)) {
      if (fdState !== state) return;
      state.over = true;
      fdDrawBar();
      fdSay("Not saved: this form was changed in another tab or by someone else since you opened it. Press Save again to put yours in its place, or reload the page to go on from theirs.");
      button.focus();
      return;
    }
    const saved = await api(`/admin/forms/${encodeURIComponent(state.id)}/model`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body,
    });
    if (fdState !== state) return;
    state.over = false;
    now().then(r => { state.read = r.model; }, () => { state.over = true; });
    state.saved = body;
    state.dirty = false;
    state.changedSincePublished = !!saved?.changedSincePublished;
    fdKept.delete(state.id);
    fdDrawBar();
    const notes = (saved?.notices || []).length;
    fdSay(`Saved.${state.changedSincePublished ? " The form is published: publish it again on its page to make this version live." : ""}${
      notes ? ` The check left ${notes} ${notes === 1 ? "note" : "notes"}, listed on the form's page.` : ""}`);
  } catch (e) {
    if (fdState !== state) return;
    if (e.body?.refusals?.length) {
      state.check = { accepted: false, refusals: e.body.refusals, notices: e.body.notices || [] };
      fdDrawProblems();
      fdDrawCanvas();
    }
    fdSay(`Not saved: ${lowerFirst(e.message || String(e))}`);
    fdDrawBar();
    $("fdProblems").hidden ? button.focus() : $("fdProblems").querySelector("button, h3")?.focus();
  }
}

window.addEventListener("beforeunload", event => {
  if (fdState?.dirty && $("view-formdesign")?.classList.contains("on")) { event.preventDefault(); event.returnValue = ""; }
});

// ------------------------------------------------------------------------------------------------- the events

/** Deletes a question or a whole group, says what went, and offers it back once (the UX review of 2026-11-09). */
function fdDeleteWithUndo(node, name) {
  const inside = node.children ? fdWalk(node).length : 0;
  // Whole sentences through the catalog: the name is the author's and stays as written (review 38).
  const said = !inside ? fdT("{0} was deleted.", name) : inside === 1 ? fdT("{0} and the one question in it deleted.", name)
    : fdT("{0} and the {1} questions in it deleted.", name, inside);
  const all = fdWalk(fdTree());
  const at = all.findIndex(n => n.row === node.row);
  fdRemember(said, at);
  fdDelete(node);
  fdState.selected = null;
  fdChanged(true, true);
  fdSelectTab("add", false);
  fdSay(said);
  const next = fdWalk(fdTree())[Math.max(0, at - 1)];
  (next ? fdCardButton(next.row) : $("fdUndo"))?.focus();
}

const fdNarrow = () => window.matchMedia("(max-width: 960px)").matches;

function fdPick(row, tab = "edit") {
  fdState.selected = row;
  fdState.addAfter = null;
  fdDrawCanvas();
  if (fdState.tab === "add") fdDrawAdd();
  fdSelectTab(tab, false);
  // One column on a phone puts the properties under the whole form; they are brought up, or the tap looks like nothing.
  if (fdNarrow()) {
    $("fdPanel").scrollIntoView({ block: "start" });
    $("fdEditHead")?.focus({ preventScroll: true });
  }
}

/** The card of a row, its pick button, for focus. */
const fdCardButton = row => row ? $("fdCanvas").querySelector(`[data-fd-key="${fdKey(row)}"] [data-fd-act="pick"]`) : null;

// ------------------------------------------------------------------------------------------- undo and redo (§5.8)

/** The most changes Undo goes back through. */
const FD_HISTORY = 100;

/**
 * Remembers the form as it was before a change. Typing in one box is one change until the typing pauses, or Undo
 * would take back a letter at a time; anything else is a change of its own.
 */
function fdRecord(now) {
  if (now === fdState.shown) return;
  const from = document.activeElement?.matches?.(":is(#fdPanel, #fdTools) :is(input[type=text], input[type=url], input[type=number], textarea, input:not([type]))")
    ? document.activeElement.id || document.activeElement.dataset.fdChoiceCell || "text" : null;
  const typing = from && from === fdState.lastFrom && Date.now() - fdState.lastAt < 1500;
  if (!typing) {
    fdState.past.push(fdState.shown);
    if (fdState.past.length > FD_HISTORY) fdState.past.shift();
  }
  fdState.future = [];
  fdState.shown = now;
  fdState.lastFrom = from;
  fdState.lastAt = Date.now();
  fdDrawHistory();
}

function fdDrawHistory() {
  const undo = $("fdHistUndo");
  const redo = $("fdHistRedo");
  if (!undo || !redo) return;
  undo.disabled = !fdState.past.length || fdState.published;
  redo.disabled = !fdState.future.length || fdState.published;
}

/** Goes one change back (-1) or forward (1), keeping the chosen card where it was in the form if it is still there. */
function fdHistoryStep(step) {
  const from = step < 0 ? fdState.past : fdState.future;
  const to = step < 0 ? fdState.future : fdState.past;
  if (!from.length) return false;
  const at = fdState.selected ? fdWalk(fdTree()).findIndex(n => n.row === fdState.selected) : -1;
  // A card's button is drawn again, and a focus left on it would fall to the page's top.
  const onCanvas = $("fdCanvas")?.contains(document.activeElement);
  // A control in the panel is drawn again too; the author goes on from the same one if it is still there (review 38).
  const inPanel = document.activeElement?.closest?.("#fdPanel, #fdTools") ? document.activeElement.id : "";
  to.push(fdState.shown);
  fdState.shown = from.pop();
  fdState.model = JSON.parse(fdState.shown);
  fdState.lastFrom = null;
  fdState.undo = null;
  const nodes = fdWalk(fdTree());
  fdState.selected = at >= 0 ? (nodes[Math.min(at, nodes.length - 1)]?.row || null) : null;
  fdState.dirty = fdState.shown !== fdState.saved;
  if (fdState.dirty) fdKept.set(fdState.id, fdState.shown); else fdKept.delete(fdState.id);
  fdDrawBar();
  fdDrawCanvas();
  fdSelectTab(fdState.tab, false);
  fdScheduleCheck(700);
  fdDrawHistory();
  const again = inPanel && $(inPanel);
  if (again && again.closest("#fdPanel, #fdTools")) again.focus();
  else if (onCanvas || document.activeElement === document.body) {
    (fdCardButton(fdState.selected) || $("fdCanvas")?.querySelector('[data-fd-act="pick"]') || $("fdTitle"))?.focus();
  }
  // How many are left, so two undos in a row are two different sentences and both are read out.
  const left = from.length;
  fdSay(step < 0
    ? (left ? fdT("One change undone. {0} more can be undone.", left) : "One change undone. Nothing more can be undone.")
    : (left ? fdT("One change redone. {0} more can be redone.", left) : "One change redone. Nothing more can be redone."));
  return true;
}

// ------------------------------------------------------------------------------------------------- undo (one step)

/** Remembers the form before a delete, so the delete can be taken back from the line that says it happened. */
function fdRemember(said, at) {
  fdState.undo = { said, at };
}

function fdUndoOffer(undo) {
  const button = $("fdUndo");
  if (!button) return;
  button.hidden = !undo;
  if (undo) button.setAttribute("aria-label", `Undo: ${undo.said}`);
}

document.addEventListener("click", event => {
  if (!fdState || !(event.target instanceof Element) || !event.target.closest("#view-formdesign")) return;
  if (fdToolsFloat() && fdState.toolsOpen && event.target.closest("#fdCanvas, .fdside")) { fdState.toolsOpen = false; fdDrawRail(); }
  if (event.target.closest("#fdSkip")) { event.preventDefault(); $(`fdTab-${fdState.tab}`).focus(); return; }
  const t = event.target.closest("button");
  if (!t) return;

  if (t.id === "fdSave") { fdSave(); return; }
  if (t.id === "fdThemeCopy") { fdCopyTheme(); return; }
  // ADR-362 §5.27: Survey123's Use a survey link, as the address of this form's page opening the answer just sent.
  if (t.id === "fdThanksView" || t.id === "fdThanksEdit") {
    const box = $("fdSetThanks");
    // A token, not an address: the page names it and addresses it on its own host (ux review 60).
    const token = t.id === "fdThanksEdit" ? "{editAnswer}" : "{viewAnswer}";
    const at = box.selectionStart ?? box.value.length;
    let to = box.selectionEnd ?? at;
    // The spaces after the caret would start the next line (ux review 61): they go with the insert.
    to += /^[ \t]*/.exec(box.value.slice(to))[0].length;
    const before = box.value.slice(0, at), after = box.value.slice(to);
    const text = (before && !/\n$/.test(before) ? "\n" : "") + token + (after && !/^\n/.test(after) ? "\n" : "");
    box.focus();
    box.setSelectionRange(at, to);
    // insertText keeps the box's own undo; a browser without it gets setRangeText.
    if (!document.execCommand || !document.execCommand("insertText", false, text)) {
      box.setRangeText(text, at, to, "end");
      box.dispatchEvent(new Event("input", { bubbles: true }));
    }
    return;
  }
  if (t.id === "fdHistUndo" || t.id === "fdHistRedo") {
    fdHistoryStep(t.id === "fdHistUndo" ? -1 : 1);
    // The button stays where the focus was, unless it has nothing more to do.
    if (t.disabled) $(t.id === "fdHistUndo" ? "fdHistRedo" : "fdHistUndo")?.focus();
    return;
  }
  if (t.id === "fdPreviewOpen") { fdOpenPreview(); return; }
  if (t.id === "fdPreviewClose") { $("fdPreviewDialog").close(); $("fdPreviewOpen").focus(); return; }
  if (t.id === "fdPublish") { formPublishOnOpen = true; navigateTo(`#/item/${encodeURIComponent(fdState.id)}`); return; }
  if (t.id === "fdUndo" && fdState.undo) {
    // The bar's Undo, said here as what it takes back: one history, so Redo deletes it again (ADR-362 §5.8).
    const { said, at } = fdState.undo;
    if (!fdHistoryStep(-1)) return;
    // Back where it was, chosen, and focused: the thing that came back is the thing the person is looking for.
    fdState.selected = fdWalk(fdTree())[at]?.row || null;
    fdDrawCanvas();
    fdSelectTab(fdState.selected ? "edit" : "add", false);
    fdSay(`Undone: ${said}`);
    fdCardButton(fdState.selected)?.focus();
    return;
  }
  if (t.id === "fdToCard") { const b = fdCardButton(fdState.selected); b?.scrollIntoView({ block: "center" }); b?.focus(); return; }
  if (t.dataset.fdBuilder) {
    (t.dataset.fdBuilder === "rule" ? fdState.rawRule : fdState.rawLimits).delete(fdState.selected);
    fdDrawEdit();
    (document.querySelector('#fdPanel [data-fd-rule="q"]') || $("fdRuleAdd") || $("fdLimitMin") || $("fdLimitLength"))?.focus();
    return;
  }
  const tab = FD_TABS.find(([key]) => t.id === `fdTab-${key}`);
  if (tab) { fdState.toolsOpen = true; fdDrawRail(); fdSelectTab(tab[0]); return; }
  if (t.id === "fdToolsClose") { fdState.toolsOpen = false; fdDrawRail(); $(`fdTab-${fdState.tab}`).focus(); return; }
  // 9: on a phone, Add is under the whole form; this brings it up.
  if (t.id === "fdJumpAdd") { fdSelectTab("add", false); $("fdTools").scrollIntoView({ block: "start" }); $("fdTab-add").focus(); return; }

  if (t.dataset.fdAddAfter) {
    const grid = fdGridOf(fdState.selected ? fdNodeOf(fdState.selected) : null);
    if (!grid) return;
    fdState.addAfter = grid.row;
    fdDrawAdd();
    document.querySelector("#fdTools .fdtype")?.focus();
    return;
  }
  if (t.dataset.fdAddRow) {
    const chosen = fdState.selected ? fdNodeOf(fdState.selected) : null;
    const grid = fdGridOf(chosen);
    const row = grid && fdAddGridRow(grid, chosen);
    if (!row) return;
    fdState.selected = row;
    fdChanged();
    fdSelectTab("edit", false);
    fdSay(fdT("Row added. Its label is selected for typing."));
    fdShowNew(row);
    fdFocusNewLabel();
    $("fdLabel")?.select();
    return;
  }
  if (t.id === "fdLlCancel") { fdState.ll = null; fdDrawAdd(); document.querySelector('#fdTools [data-fd-add="locationlist"]')?.focus(); return; }
  if (t.id === "fdLlAdd") {
    if (t.getAttribute("aria-disabled") === "true") {
      if ($("fdLlStatus")) $("fdLlStatus").textContent = fdT("Give the layer's address and choose its field first.");
      $("fdLlLayer")?.focus();
      return;
    }
    const row = fdAddLocationList();
    if (!row) return;
    fdState.selected = row;
    fdChanged();
    fdDrawAdd();
    fdSelectTab("edit", false);
    fdSay(fdT("{0} added. Its label is selected for typing.", fdT("Location list")));
    fdShowNew(row);
    fdFocusNewLabel();
    $("fdLabel")?.select();
    return;
  }
  if (t.dataset.fdAdd === "locationlist") { fdDrawLocationList(); return; }
  if (t.dataset.fdAdd) {
    const spec = FD_TYPES.find(x => x.key === t.dataset.fdAdd);
    const wasPaged = /(^|\s)pages(\s|$)/.test(fdGet(fdSheet("settings"), fdSheet("settings").rows[0], "style"));
    const row = fdAdd(spec);
    fdState.selected = row;
    fdChanged();
    fdDrawAdd();
    fdSelectTab("edit", false);
    fdSay(spec.page && !wasPaged ? "Page added, and the form now shows each group as its own page. Its label is selected for typing."
      : fdT("{0} added. Its label is selected for typing.", fdT(spec.word)));
    fdShowNew(row);
    fdFocusNewLabel();
    $("fdLabel")?.select();
    return;
  }

  if (t.dataset.fdGoto) {
    const row = fdSheet("survey").rows.find(r => fdKey(r) === t.dataset.fdGoto);
    if (row) { fdPick(row); $("fdEditHead")?.focus(); }
    return;
  }

  const card = t.closest("[data-fd-key]");
  if (card && t.dataset.fdAct) {
    const row = fdSheet("survey").rows.find(r => fdKey(r) === card.dataset.fdKey);
    const node = row ? fdNodeOf(row) : null;
    if (!node) return;
    const name = fdGet(fdSheet("survey"), row, "label") || fdGet(fdSheet("survey"), row, "name");
    if (t.dataset.fdAct === "pick") { fdPick(row); return; }
    if (t.dataset.fdAct === "up" || t.dataset.fdAct === "down") {
      if (fdMove(node, t.dataset.fdAct === "up" ? -1 : 1)) { fdChanged(); fdSay(`Moved ${name} ${t.dataset.fdAct}.`); }
      return;
    }
    if (t.dataset.fdAct === "copy") {
      if (node.pair) { fdSay(fdT("A Location list is the form's location, and a table has one, so it is not duplicated.")); return; }
      fdState.selected = fdDuplicate(node);
      fdChanged();
      fdSelectTab("edit", false);
      fdSay(`${name} duplicated; the copy is selected.`);
      return;
    }
    if (t.dataset.fdAct === "delete") { fdDeleteWithUndo(node, name); return; }
  }

  // Choices.
  if (t.id === "fdChoiceAdd") {
    const list = fdListOf(fdState.selected);
    fdAddChoice(list, fdT("Choice {0}", fdChoices(list).length + 1));
    fdChanged();
    fdDrawEdit();
    const inputs = document.querySelectorAll('#fdPanel [data-fd-choice-cell="label"]');
    inputs[inputs.length - 1]?.focus();
    inputs[inputs.length - 1]?.select();
    return;
  }
  if (t.dataset.fdChoiceAct) {
    const list = fdListOf(fdState.selected);
    const own = fdChoices(list);
    const i = Number(t.closest("[data-fd-choice]").dataset.fdChoice);
    const rows = fdSheet("choices").rows;
    const row = own[i];
    if (t.dataset.fdChoiceAct === "delete") rows.splice(rows.indexOf(row), 1);
    else {
      const other = own[i + (t.dataset.fdChoiceAct === "up" ? -1 : 1)];
      const a = rows.indexOf(row), b = rows.indexOf(other);
      rows[a] = other; rows[b] = row;
    }
    fdChanged();
    fdDrawEdit();
    const target = t.dataset.fdChoiceAct === "delete" ? Math.max(0, i - 1) : i + (t.dataset.fdChoiceAct === "up" ? -1 : 1);
    document.querySelector(`#fdPanel [data-fd-choice="${target}"] [data-fd-choice-act="${t.dataset.fdChoiceAct === "delete" ? "delete" : t.dataset.fdChoiceAct}"]:not([disabled])`)?.focus()
      || document.querySelector(`#fdPanel [data-fd-choice="${target}"] input`)?.focus();
    return;
  }

  // Rules and limits.
  if (t.id === "fdRuleAdd") {
    const rule = fdRuleFromControls();
    const sources = fdRuleSources(fdState.selected);
    const asked = new Set(rule.conditions.map(c => c.q));
    const source = [...sources].reverse().find(n => !asked.has(fdGet(fdSheet("survey"), n.row, "name"))) || sources.at(-1);
    const name = fdGet(fdSheet("survey"), source.row, "name");
    const kind = fdKindOf(fdType(source.row).base);
    const first = fdType(source.row).list ? fdGet(fdSheet("choices"), fdChoices(fdType(source.row).list)[0] || [], "name") : "";
    rule.conditions.push({ q: name, op: kind === "text" ? "answered" : FD_OPERATORS[kind][0][0], v: first });
    fdWriteRule(rule);
    fdChanged();
    fdDrawEdit();
    document.querySelectorAll('#fdPanel [data-fd-rule="q"]').item(rule.conditions.length - 1)?.focus();
    return;
  }
  if (t.dataset.fdRuleDel !== undefined) {
    const rule = fdRuleFromControls();
    rule.conditions.splice(Number(t.dataset.fdRuleDel), 1);
    fdWriteRule(rule);
    fdChanged();
    fdDrawEdit();
    ($("fdRuleAdd") || $("fdEditHead"))?.focus();
    return;
  }
  if (t.dataset.fdRaw) {
    (t.dataset.fdRaw === "rule" ? fdState.rawRule : fdState.rawLimits).add(fdState.selected);
    fdDrawEdit();
    $(t.dataset.fdRaw === "rule" ? "fdRelevant" : "fdConstraint")?.focus();
  }
});

/** Typing in the Edit and Settings panels writes the cell at once; the canvas and the check follow. */
document.addEventListener("input", event => {
  if (!fdState || !(event.target instanceof Element) || !event.target.closest("#fdPanel, #fdTools")) return;
  const t = event.target;
  const survey = fdSheet("survey");
  const row = fdState.selected;

  if (t.dataset.fdCell && row) {
    const cell = t.dataset.fdCell;
    // A Location list's location reads this question's answer by name (ADR-362 §5.17): a new name is written there too.
    const pair = fdNodeOf(row)?.pair ? fdPairOf(row) : null;
    const was = fdGet(survey, row, "name");
    fdPut(survey, row, cell, t.value);
    if (cell === "name") fdAutoNames.delete(row);
    if (cell === "label" && fdAutoNames.has(row) && fdNodeOf(row)?.kind === "question") {
      const before = fdGet(survey, row, "name");
      const name = fdUnique(fdSlug(t.value), fdNames(row));
      fdPut(survey, row, "name", name);
      if ($("fdName")) $("fdName").value = name;
      fdRenameOwnList(row, before, name);
    }
    const now = fdGet(survey, row, "name");
    if (pair && now !== was && /^[A-Za-z_][A-Za-z0-9_.-]*$/.test(now)) fdPut(survey, pair.location, "calculation", fdPairCalculation(pair.url, pair.field, now, pair.quoted));
    fdChanged();
    return;
  }

  if (t.dataset.fdChoiceCell && row) {
    const list = fdListOf(row);
    const choice = fdChoices(list)[Number(t.closest("[data-fd-choice]").dataset.fdChoice)];
    const sheet = fdSheet("choices");
    fdPut(sheet, choice, t.dataset.fdChoiceCell, t.value);
    if (t.dataset.fdChoiceCell === "name") fdAutoNames.delete(choice);
    if (t.dataset.fdChoiceCell === "label" && fdAutoNames.has(choice)) {
      const taken = new Set(fdChoices(list).filter(r => r !== choice).map(r => fdGet(sheet, r, "name")));
      const value = fdUnique(fdSlug(t.value), taken);
      fdPut(sheet, choice, "name", value);
      const box = t.closest("li").querySelector('[data-fd-choice-cell="name"]');
      if (box) box.value = value;
    }
    fdChanged(false);
    return;
  }

  if (t.dataset.fdRange && row) {
    const keys = ["start", "end", "step"];
    const values = Object.fromEntries(keys.map(k => [k, $(`fdRange-${k}`)?.value ?? ""]));
    fdPut(survey, row, "parameters", keys.filter(k => values[k] !== "").map(k => `${k}=${values[k]}`).join(" "));
    fdChanged(false);
    return;
  }

  if (t.dataset.fdLimit && row) {
    const base = fdType(row).base;
    const limits = { min: $("fdLimitMin")?.value ?? "", max: $("fdLimitMax")?.value ?? "", length: $("fdLimitLength")?.value ?? "" };
    fdPut(survey, row, "constraint", fdLimitsText(base, limits));
    fdChanged(false);
    return;
  }

  if (t.dataset.fdRule === "v" && row) {
    fdWriteRule(fdRuleFromControls());
    fdChanged();
    return;
  }

  // ADR-362 §5.26: a theme writes its four colours.
  if (t.dataset.fdTheme) {
    const custom = fdState.themeCustom;
    const theme = FD_THEMES.find(([key]) => key === t.dataset.fdTheme);
    if (theme) fdApplyTheme(theme[2]);
    else if (t.dataset.fdTheme === "custom" && custom) fdApplyTheme(custom);
    fdState.themeCustom = custom;
    t.checked = true;
    return;
  }

  // A colour picker writes its colour into the text box beside it, which is what is kept (ADR-362 §5.1).
  if (t.dataset.fdColourFor) {
    const box = $(t.dataset.fdColourFor);
    box.value = t.value;
    box.dispatchEvent(new Event("input", { bubbles: true }));
    return;
  }

  if (t.dataset.fdSetting) {
    const settings = fdSheet("settings");
    fdPut(settings, settings.rows[0], t.dataset.fdSetting, t.value);
    fdChanged(t.dataset.fdSetting === "form_title" || /^graticula:(header_color|header_text_color|page_color|description|input_color|input_text_color|page_image)$/.test(t.dataset.fdSetting));
    const picker = document.querySelector(`[data-fd-colour-for="${t.id}"]`);
    if (picker && /^#[0-9a-f]{6}$/i.test(t.value)) picker.value = t.value.toLowerCase();
    if (picker) fdSayContrast();
    if (t.id === "fdSetPageImage" || t.id === "fdSetHeaderImage") fdCheckPicture(t);
    if (picker) {
      const now = FD_THEME_BOXES.map(id => ($(id)?.value || "").trim().toLowerCase());
      const match = FD_THEMES.find(([, , colours]) => colours.every((c, i) => c === now[i]));
      if (match) document.querySelectorAll("[data-fd-theme]").forEach(r => { r.checked = r.dataset.fdTheme === match[0]; });
      else if (!fdApplyingTheme) fdKeepCustom(now);
    }
  }
});

/** Checkboxes and selects, whose change is the edit. */
document.addEventListener("change", event => {
  if (!fdState || !(event.target instanceof Element) || !event.target.closest("#fdPanel, #fdTools")) return;
  const t = event.target;
  const survey = fdSheet("survey");
  const row = fdState.selected;

  if (t.id === "fdSetHeaderFile") { fdUploadHeaderPicture(t); return; }
  if (t.id === "fdSetPageFile") { fdUploadHeaderPicture(t, "fdSetPageImage", "fdSetPageStatus"); return; }
  if (t.id === "fdRequired" && row) { fdPut(survey, row, "required", t.checked ? "yes" : ""); fdChanged(); return; }
  if (t.id === "fdReadOnly" && row) {
    const column = fdCol(survey, "readonly") >= 0 && fdCol(survey, "read_only") < 0 ? "readonly" : "read_only";
    fdPut(survey, row, column, t.checked ? "yes" : "");
    fdChanged();
    return;
  }
  if (t.id === "fdAppearance" && t.tagName === "SELECT" && row) { fdPut(survey, row, "appearance", t.value); fdChanged(); return; }
  if (t.id === "fdLocator" && row) { fdPut(survey, row, "bind::esri:parameters", fdWithLocator(fdGet(survey, row, "bind::esri:parameters"), t.value)); fdChanged(); return; }
  if (t.id === "fdLlLayer") { clearTimeout(fdLlTimer); fdReadLocationLayer(t.value); return; }
  if (t.id === "fdTypePick" && row) {
    const spec = FD_TYPES.find(x => x.key === t.value);
    fdChangeType(row, spec);
    fdChanged();
    fdDrawEdit();
    $("fdTypePick")?.focus();
    fdSay(fdT("The type is now {0}.", fdT(spec.word)));
    return;
  }
  if (t.dataset.fdSettingSelect) {
    const settings = fdSheet("settings");
    fdPut(settings, settings.rows[0], t.dataset.fdSettingSelect, t.value);
    fdChanged(false);
    return;
  }
  if ((t.dataset.fdRule === "q" || t.dataset.fdRule === "op" || t.id === "fdRuleAll") && row) {
    const rule = fdRuleFromControls();
    // A new question or comparison may want a different kind of value; the panel is drawn again to offer it.
    if (t.dataset.fdRule === "q") {
      const c = rule.conditions[Number(t.dataset.fdAt)];
      const source = fdRuleSources(row).find(n => fdGet(survey, n.row, "name") === c.q);
      const kind = fdKindOf(source ? fdType(source.row).base : "text");
      if (!FD_OPERATORS[kind].some(([v]) => v === c.op)) c.op = FD_OPERATORS[kind][0][0];
      const list = source && fdType(source.row).list;
      if (list && (kind === "choice" || kind === "multiple")) c.v = fdGet(fdSheet("choices"), fdChoices(list)[0] || [], "name");
    }
    fdWriteRule(rule);
    fdChanged();
    const focusId = t.dataset.fdAt !== undefined ? `[data-fd-rule="${t.dataset.fdRule}"][data-fd-at="${t.dataset.fdAt}"]` : "#fdRuleAll";
    fdDrawEdit();
    document.querySelector(`#fdPanel ${focusId}`)?.focus();
    return;
  }
  if (t.id === "fdSetPages") {
    const settings = fdSheet("settings");
    const style = fdGet(settings, settings.rows[0], "style").split(/\s+/).filter(s => s && s !== "pages");
    if (t.checked) style.push("pages");
    fdPut(settings, settings.rows[0], "style", style.join(" "));
    fdChanged(false);
  }
});

/**
 * The canvas is one stop in the tab order: Up and Down go from card to card, Alt with them moves the card, Delete deletes
 * it with its undo, and Enter chooses it. Five stops a card put two hundred before the tools on a long form.
 */
document.addEventListener("keydown", event => {
  if (!fdState || !(event.target instanceof Element) || !event.target.matches("#fdCanvas [data-fd-act=pick]")) return;
  const picks = [...$("fdCanvas").querySelectorAll("[data-fd-act=pick]")];
  const at = picks.indexOf(event.target);
  const row = fdSheet("survey").rows.find(r => fdKey(r) === event.target.closest("[data-fd-key]").dataset.fdKey);
  const node = row ? fdNodeOf(row) : null;
  if (!node) return;
  const name = fdGet(fdSheet("survey"), row, "label") || fdGet(fdSheet("survey"), row, "name");
  if ((event.key === "ArrowDown" || event.key === "ArrowUp") && event.altKey && !fdState.published) {
    event.preventDefault();
    const up = event.key === "ArrowUp";
    if (fdMove(node, up ? -1 : 1)) { fdState.selected = row; fdChanged(); fdCardButton(row)?.focus(); fdSay(`Moved ${name} ${up ? "up" : "down"}.`); }
    return;
  }
  if (event.key === "ArrowDown" || event.key === "ArrowUp" || event.key === "Home" || event.key === "End") {
    event.preventDefault();
    const to = event.key === "Home" ? 0 : event.key === "End" ? picks.length - 1
      : Math.min(picks.length - 1, Math.max(0, at + (event.key === "ArrowDown" ? 1 : -1)));
    for (const p of picks) p.tabIndex = -1;
    picks[to].tabIndex = 0;
    picks[to].focus();
    return;
  }
  if (event.key === "Delete" && !fdState.published) {
    event.preventDefault();
    fdDeleteWithUndo(node, name);
  }
});

/**
 * Ctrl+Z and Ctrl+Y (or Ctrl+Shift+Z) undo and redo the designer's changes — except in a text box, where they are the
 * box's own, taking back what was typed in it, as every text box does.
 */
document.addEventListener("keydown", event => {
  if (!fdState || !$("view-formdesign")?.classList.contains("on") || !(event.ctrlKey || event.metaKey) || event.altKey) return;
  const key = /^[a-z]$/i.test(event.key) ? event.key.toLowerCase() : (/^Key([ZY])$/.exec(event.code)?.[1] || "").toLowerCase();
  if (key !== "z" && key !== "y") return;
  // A text box takes back its own typing; a select, a checkbox or a slider has no undo of its own, so the designer's is used.
  if (event.target instanceof Element && event.target.matches(
    "input:not([type=checkbox]):not([type=radio]):not([type=range]):not([type=button]):not([type=color]), textarea, [contenteditable]")) return;
  if (!$("view-formdesign").contains(document.activeElement) && document.activeElement !== document.body) return;
  event.preventDefault();
  fdHistoryStep(key === "y" || event.shiftKey ? 1 : -1);
});

/** Arrow keys move between the panel's tabs, as a tab list's do. */
document.addEventListener("keydown", event => {
  if (!fdState || !(event.target instanceof Element) || event.target.getAttribute("role") !== "tab" || !event.target.closest("#fdTabs")) return;
  const keys = FD_TABS.map(([key]) => key);
  const at = keys.indexOf(fdState.tab);
  const to = event.key === "ArrowRight" || event.key === "ArrowDown" ? (at + 1) % keys.length
    : event.key === "ArrowLeft" || event.key === "ArrowUp" ? (at + keys.length - 1) % keys.length
    : event.key === "Home" ? 0 : event.key === "End" ? keys.length - 1 : -1;
  if (to < 0) return;
  event.preventDefault();
  fdSelectTab(keys[to]);
});

/** New item › Form › Design a blank form: the item is made with an empty model and the designer opens on it. */
async function fdCreateBlank(button) {
  const says = $("formNewSays");
  const title = $("formNewTitle").value.trim();
  if (!title) {
    says.textContent = "Give the form a title first; a blank form has no workbook to take one from.";
    says.classList.add("bad-inline");
    $("formNewTitle").setAttribute("aria-invalid", "true");
    $("formNewTitle").focus();
    return;
  }
  button.disabled = true;
  says.classList.remove("bad-inline");
  says.textContent = `Making ${title}…`;
  try {
    const made = await api("/admin/forms", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ title, model: fdBlankModel(title) }),
    });
    $("addItem").close();
    navigateTo(`#/item/${encodeURIComponent(made.id)}/design`);
  } catch (e) {
    button.disabled = false;
    says.textContent = `Not made: ${lowerFirst(e.message || String(e))}`;
    says.classList.add("bad-inline");
  }
}

document.addEventListener("click", event => {
  const t = event.target instanceof Element ? event.target.closest("#formBlank") : null;
  if (t) fdCreateBlank(t);
});
