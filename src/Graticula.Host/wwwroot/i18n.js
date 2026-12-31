/*
  The pages' words in the reader's language — ADR-349.

  Loaded first in every page's <head>, before anything that writes words. It chooses a language — the reader's own
  choice kept in this browser, else the organization's default (org-locale.js, ADR-351), else the first of the
  browser's languages that Graticula has, else English — loads that
  language's words (locales/<lang>.js) before the page's other scripts run, and from then on translates what the page
  shows: text, and the title, placeholder, aria-label and alt a person reads, as it is written and whenever it changes.

  A key is the English text with its white space made single. A key may hold values, {0} {1} …, which match whatever
  the page wrote there and are carried into the translation; a translation may choose between a singular and a plural
  with {0#one|other}. What has no translation stays English, so a missing word is never an empty one.

  Nothing a person wrote is translated: an element marked translate="no" — a title, a name, a field's value, a form's
  question — and what is inside it is left as it is, and so are inputs' values, code and scripts.
*/
(function (root) {
  "use strict";

  var LANGUAGES = { en: "English", tr: "Türkçe", de: "Deutsch", es: "Español", hi: "हिन्दी", ar: "العربية" };
  /** The languages written right to left: the page is turned, a map is not. */
  var RIGHT_TO_LEFT = { ar: true };
  var STORE = "graticula-lang";
  /**
   * How numbers are written, chosen apart from the language (owner, 2026-12-14): a Turkish reader may want 1,234.5 and
   * an English one 1.234,5. Each style is the locale that writes it; "auto" is the page's language, as dates are.
   */
  var NUMBERS = "graticula-numbers";
  /** The select a reload was asked from, kept for the reloaded page (sessionStorage). */
  var REFOCUS = "graticula-refocus";
  var NUMBER_STYLES = { comma: "en-US", dot: "de-DE", space: "fr-FR" };
  var NUMBER_SAMPLES = { comma: "1,234.5", dot: "1.234,5", space: "1 234,5" };
  // The browser's own, kept before numbersInStyle changes it, so the default option can show what it writes.
  var ownNumber = Number.prototype.toLocaleString;
  // aria-valuetext too: a slider's value is said in words, and they are the page's (ADR-361 review 15).
  var ATTRIBUTES = ["title", "placeholder", "aria-label", "alt", "aria-roledescription", "label", "aria-valuetext"];
  // Drawn by a style sheet's content: attr(…), and matched by its selectors in English: the translation is written
  // to data-…-t beside it, which the sheets prefer when it is there (console.css, 2026-12-13).
  var DRAWN = ["data-l", "data-label", "data-note"];
  var SKIP = { SCRIPT: 1, STYLE: 1, TEXTAREA: 1, CODE: 1, PRE: 1, NOSCRIPT: 1, TEMPLATE: 1 };
  /**
   * The organization's defaults, written by org-locale.js just before this script (ADR-351): what a reader who has not
   * chosen sees. Either may be missing, and so may the script, when the page is opened with no server behind it.
   */
  var ORG = (function () {
    var given = root.GraticulaOrgLocale || {};
    return {
      language: LANGUAGES[given.language] ? given.language : null,
      numbers: NUMBER_STYLES[given.numbers] ? given.numbers : null
    };
  })();

  /**
   * The language this page is in: the organization's when it has set one, else the reader's choice kept in this browser,
   * else the browser's first one Graticula has, else English. The organization's comes first by the owner's decision of
   * 2026-12-16 ("genel ayarlarda dil ne ise o olacak"), which reversed ADR-351's order.
   */
  function choose() {
    // An app its author offers in several languages (ADR-384 §5.7), in the one its reader chose: this page only.
    var app = /\/experience\.html$/.test((root.location && root.location.pathname) || "") && /[?&]id=([A-Za-z0-9_-]{1,64})(?:&|$)/.exec(root.location.search);
    if (app) {
      var here = null;
      try { here = root.localStorage && root.localStorage.getItem("graticula-page-lang:" + app[1]); } catch (e) { here = null; }
      if (here && LANGUAGES[here]) return here;
    }
    if (ORG.language) return ORG.language;
    var kept = null;
    try { kept = root.localStorage && root.localStorage.getItem(STORE); } catch (e) { kept = null; }
    if (kept && LANGUAGES[kept]) return kept;
    var said = (root.navigator && (root.navigator.languages || [root.navigator.language])) || [];
    for (var i = 0; i < said.length; i++) {
      var code = String(said[i] || "").toLowerCase().split("-")[0];
      if (LANGUAGES[code]) return code;
    }
    return "en";
  }

  var squash = function (text) { return String(text).replace(/\s+/g, " ").trim(); };
  var escapeRe = function (text) { return text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"); };

  /**
   * A language's words made ready: the exact ones in a map, the ones with values as patterns, each found by a word of
   * its own text, so a text node is matched against the few patterns that could fit it rather than all of them.
   */
  function compile(words) {
    var exact = Object.create(null), byWord = Object.create(null), count = 0;
    for (var key in words) {
      if (!Object.prototype.hasOwnProperty.call(words, key)) continue;
      var value = words[key];
      if (typeof value !== "string" || !value) continue;
      if (!/\{\d+\}/.test(key)) { exact[key] = value; continue; }
      var order = [];
      // A word of the key's own, not one a value is written against ("membership{1}" is "memberships" on the page).
      var literal = key.split(" ").filter(function (w) { return !/\{\d+\}/.test(w) && /[A-Za-z]{2}/.test(w); });
      // A key with no word of its own — "{0} h{1}", an hour — is tried against every text. There a value glued to a
      // letter begins with something other than a letter, or "her katmanı" was "{0} h" + "er…" and read "saer" in
      // Turkish (ux review 16). A key with words of its own keeps its plural glue: "membership{1}" + "s".
      // Bare is no two letters together once the values are taken out: "{0} item{1}" has a word of its own, "item",
      // though the value is glued to it (ux review 17: counting it bare left every plural English).
      var bare = !/[A-Za-z]{2}/.test(key.replace(/\{\d+\}/g, ""));
      var parts = key.split(/(\{\d+\})/);
      var counted = false;
      // Which of the values the key itself sets apart, after a colon or an opening quote: any text may stand there.
      var apart = [];
      // Two values and a small word — "{0} of {1}" — would take apart what people wrote: on the page they are two numbers.
      var tight = /^\{\d+\} [a-z]+ \{\d+\}$/.test(key);
      var source = "^" + parts.map(function (part, i) {
        var m = /^\{(\d+)\}$/.exec(part);
        // Empty is a value too: English's plural {1} is "" for one ("1 item").
        if (m) {
          order.push(Number(m[1]));
          apart.push(i > 0 && /(: ?|["“‘'(])$/.test(parts[i - 1]));
          if (tight) return "(\\d[\\d.,\\s]*)";
          // A value the translation does not use is English's plural ending ("service{1}"), and an ending is not several
          // words: "A service or layer named 'x' already exists." read "A servis" and lost the rest (ux review 2026-12-27).
          if (i > 0 && /[A-Za-z]$/.test(parts[i - 1]) && !new RegExp("\\{" + m[1] + "[#}]").test(value)) {
            counted = true;
            return "([A-Za-z]{0,3})";
          }
          var glued = bare && i > 0 && /[A-Za-z]$/.test(parts[i - 1]);
          return glued ? "((?![A-Za-z\\u00C0-\\u024F\\u0370-\\u06FF\\u0900-\\u097F])[\\s\\S]*?)" : "([\\s\\S]*?)";
        }
        return escapeRe(part);
      }).join("") + "$";
      // The longest is the one least shared with other keys; a key with none is tried against every text.
      var anchor = literal.length ? literal.sort(function (a, b) { return b.length - a.length; })[0].toLowerCase() : "*";
      // How much of the key is its own words: when two keys fit a text, the one that says more of it is the one
      // meant — "{0} layer{1} from {2}.{3}" over "{0} from {1}." (ux review 2026-12-13).
      var weight = key.replace(/\{\d+\}/g, "").length;
      (byWord[anchor] = byWord[anchor] || []).push({ re: new RegExp(source), order: order, value: value, weight: weight, counted: counted, apart: apart });
      count++;
    }
    return { exact: exact, byWord: byWord, patterns: count };
  }

  var lang = choose();
  var ready = null;
  var plural = null;

  /**
   * A value as the number it was written from, in the page's number style: "1.000" is a thousand where the point groups
   * and "1,5" one and a half where the comma is the decimal, so a plural is chosen for the number the reader sees.
   */
  var decimalMark = null;
  function readNumber(v) {
    if (decimalMark === null) decimalMark = /[,.]/.exec((1.5).toLocaleString()) ? /[,.]/.exec((1.5).toLocaleString())[0] : ".";
    var text = String(v).replace(/[\u2212]/g, "-");
    var kept = "";
    for (var i = 0; i < text.length; i++) {
      var ch = text[i];
      if (ch >= "0" && ch <= "9" || ch === "-") kept += ch;
      else if (ch === decimalMark) kept += ".";
    }
    // No digit is no number, not zero: "read and edit" chose Arabic's zero form, and the MCP card said it offered no
    // tools (ux review 2026-12-27).
    return /\d/.test(kept) ? Number(kept) : NaN;
  }

  function words() {
    if (ready) return ready;
    var all = root.GRATICULA_I18N && root.GRATICULA_I18N[lang];
    if (!all) return null;
    ready = compile(all);
    try { plural = new Intl.PluralRules(lang); } catch (e) { plural = null; }
    return ready;
  }

  /**
   * A translation with its values put back: {0} is the first value. {0#one|other} chooses between two forms by it, and
   * {0#one=…|two=…|few=…|many=…|zero=…|other=…} names the forms of a language that has more (Arabic has six).
   */
  function fill(template, values, rules) {
    rules = rules === undefined ? plural : rules;
    var out = "", i = 0, text = String(template);
    while (i < text.length) {
      var open = text.indexOf("{", i);
      if (open < 0) { out += text.slice(i); break; }
      out += text.slice(i, open);
      var m = /^\{(\d+)(#|\})/.exec(text.slice(open));
      if (!m) { out += "{"; i = open + 1; continue; }
      var v = values[Number(m[1])];
      if (m[2] === "}") { out += v === undefined ? m[0] : v; i = open + m[0].length; continue; }
      // A choice: read to its own closing brace, counting the braces of the values written inside its forms.
      var depth = 1, j = open + m[0].length, body = "";
      for (; j < text.length; j++) {
        if (text[j] === "{") depth++;
        else if (text[j] === "}" && --depth === 0) break;
        body += text[j];
      }
      i = j + 1;
      if (v === undefined) { out += text.slice(open, i); continue; }
      var forms = [], cur = "", d = 0;
      for (var k = 0; k < body.length; k++) {
        var ch = body[k];
        if (ch === "{") d++; else if (ch === "}") d--;
        if (ch === "|" && d === 0) { forms.push(cur); cur = ""; } else cur += ch;
      }
      forms.push(cur);
      var number = readNumber(v);
      var form = rules && isFinite(number) ? rules.select(number) : (number === 1 ? "one" : "other");
      var chosen;
      if (/^(zero|one|two|few|many|other)=/.test(forms[0])) {
        var named = {};
        for (var f = 0; f < forms.length; f++) {
          var eq = forms[f].indexOf("=");
          named[forms[f].slice(0, eq)] = forms[f].slice(eq + 1);
        }
        chosen = named[form] !== undefined ? named[form] : named.other !== undefined ? named.other : "";
      } else {
        chosen = form === "one" ? forms[0] : (forms[1] !== undefined ? forms[1] : forms[0]);
      }
      out += fill(chosen, values, rules);
    }
    return out;
  }

  /**
   * The words a person wrote that the page has shown so far, as it marked them. A sentence is told apart from the name
   * in it by its capital, so a member called "ruler" or a layer called "roads" was read as our word where the page puts
   * it in a sentence it cannot mark: a check box's "Select roads", a line said aloud (ADR-349 condition 3). Only a text
   * that would be translated is kept.
   */
  var names = Object.create(null), nameCount = 0;
  function noteName(value) {
    var core = squash(String(value));
    if (!core || core.length > 200 || names[core] || nameCount >= 5000) return;
    var w = words();
    if (!w || (w.exact[core] === undefined && !/^[a-z\d]/.test(core))) return;
    names[core] = true;
    nameCount++;
  }
  /** A cell of somebody's table, or code: left alone, but what it holds ("open", "minutes") is no name to keep. */
  function isValue(element) {
    return !!SKIP[element.nodeName] || (element.nodeName === "TD" && !element.classList.contains("name"));
  }
  /** Every text inside an element marked as a person's words, its own hints apart. */
  function noteNames(top) {
    var marked = top.querySelectorAll ? Array.prototype.slice.call(top.querySelectorAll('[translate="no"]')) : [];
    if (top.getAttribute && top.getAttribute("translate") === "no") marked.push(top);
    for (var i = 0; i < marked.length; i++) {
      if (SKIP[marked[i].nodeName]) continue;
      var texts = marked[i].ownerDocument.createTreeWalker(marked[i], 4), n;
      while ((n = texts.nextNode())) if (n.parentNode && leftAlone(n.parentNode) && !isValue(n.parentNode)) noteName(n.nodeValue);
    }
  }

  /** The words of one text in this language, or null when there are none for it. */
  function translateCore(core) {
    var w = words(), whole = match(w, core, plural);
    if (whole !== null || !w) return whole;
    // Several of our sentences written into one text, each a key of its own — a role's description, then who holds it —
    // are read one by one, when every one of them is ours.
    var parts = core.split(/(?<=[.!?…]) (?=[A-Z0-9“"])/);
    if (parts.length < 2 || parts.length > 12) return null;
    var out = [];
    for (var i = 0; i < parts.length;) {
      // The longest run first: a description of two sentences is one key.
      var said = null, end = parts.length;
      for (; end > i; end--) {
        said = match(w, parts.slice(i, end).join(" "), plural);
        if (said !== null) break;
      }
      if (said === null) return null;
      out.push(said);
      i = end;
    }
    return out.join(" ");
  }

  /** Whether a value is a piece of an English sentence rather than a name: some length, begun small, and small words in it. */
  function isProse(v, w, rules) {
    if (!v || names[v] || !/^[\s,;:.]*[a-z]/.test(v) || !/\S \S+ \S+ \S/.test(v)) return false;
    var small = v.match(/\b(the|a|an|is|are|was|were|and|of|to|which|that|not|its|it|with|for|from|by|in|on|be|you|this|when|at)\b/g);
    return !!small && small.length >= 2 && w.exact[v] === undefined && match(w, v, rules) === null;
  }

  /** The words of one text among compiled words, or null: an exact key first, then the patterns its words point to. */
  function match(w, core, rules) {
    if (!w || !core) return null;
    if (w.exact[core] !== undefined) return w.exact[core];
    if (!w.patterns) return null;
    // Every pattern a word of the text points to is tried, and the one with the most words of its own wins.
    var seen = Object.create(null), best = null, found = null, bestNamed = false;
    var tokens = core.toLowerCase().split(" ").concat("*");
    for (var i = 0; i < tokens.length; i++) {
      var token = tokens[i];
      if (!token || seen[token]) continue;
      seen[token] = true;
      var list = w.byWord[token];
      if (!list) continue;
      for (var j = 0; j < list.length; j++) {
        // A little lighter pattern may still win, on a name the page has marked: "Show {0}" before "{0} layer" around a layer
        // called Canary map layer.
        if (best && (bestNamed ? list[j].weight <= best.weight : list[j].weight + 4 <= best.weight)) continue;
        var m = list[j].re.exec(core);
        var named = !!m && m.slice(1).some(function (v) { return !!v && names[v]; });
        if (m && best && !named && list[j].weight <= best.weight + (bestNamed ? 4 : 0)) continue;
        // What a plural counts is a number, or a word or two for one ("no", "all of"): not the start of another sentence.
        if (m && list[j].counted && !/\d/.test(m.slice(1).join(" ")) && m.slice(1).some(function (v) { return / \S+ /.test(v); })) continue;
        // "{0} is {1}." has almost no words of its own, and took "…is already registered here. The database is healthy; …"
        // apart: the reader got half of each language. Such a pattern is one sentence, so its values do not hold the end of one.
        if (m && list[j].weight < 8 && m.slice(1).some(function (v) { return /[a-z][.!?] [A-Z]/.test(v); })) continue;
        // A short pattern is a phrase, and what it takes is a name or a count. "Share {0}" took the whole of "Share an item
        // with anybody at all. …" and left the reader half of each language (ADR-349 condition 4, 2026-12-31).
        if (m && list[j].weight < 24 && m.slice(1).some(function (v, n) { return !list[j].apart[n] && isProse(v, w, rules); })) continue;
        if (m) { best = list[j]; found = m; bestNamed = named; }
      }
    }
    if (!best) return null;
    var values = [];
    for (var k = 0; k < best.order.length; k++) {
      // A value that is itself one of the page's own words in lower case — "this month", "it is", "minutes" — is
      // translated too, or the reader's sentence carries an English phrase in its middle. A capitalised value is left
      // alone: that is where a name goes, and a layer called "Content" is not the word Content. A count with its word
      // — "6 places" — is matched as a text of its own. The value is shorter than the text it came from, so this ends.
      var v = found[k + 1];
      if (v && names[v]) {
        // A name the page has shown and marked as one.
      } else if (v && /^[A-Za-z]+(Error|Exception|Interrupt|Exit|Warning)(: |$)/.test(v)) {
        // What Python said of somebody's tool or raster function is theirs, however like one of our patterns it is (ADR-395).
      } else if (v && v.length < core.length && (/^[a-z]/.test(v) || /^\d[\d,.]* [a-z]/.test(v))) {
        var inner = match(w, v, rules);
        if (inner !== null) v = inner;
      } else if (v && /\S \S/.test(v) && /[.!?…]\s*$/.test(v)) {
        // A whole sentence of ours added at the end — " Not saved yet." — is ours even with its capital; a name is
        // not several words ending in a full stop.
        var said = v.replace(/^\s+|\s+$/g, "");
        if (w.exact[said] !== undefined) v = v.replace(said, w.exact[said]);
        else if (/^\S+( \S+){5}/.test(said) && !/[.!?] [A-Z]/.test(said)) {
          // One of ours with a name in it, as long as the ones the next case takes ("There is no class named X with …").
          var ours = match(w, said, rules);
          if (ours !== null) v = v.replace(said, ours);
        }
      } else if (v && /\S+ \S+ \S+ \S+ \S/.test(v)) {
        // A sentence of ours whose full stop the outer pattern took — "It could not be read: {0}." around "The map has
        // no layer "x" that can be read here." — read with the stop put back (ux round 89, C5). Five words at least: a
        // name is seldom that long, and one that is would have to be one of the page's sentences to be changed.
        var whole = v.replace(/^\s+|\s+$/g, "");
        var back = match(w, whole + ".", rules);
        if (back !== null) v = v.replace(whole, back.replace(/[.\u06D4\u3002]\s*$/, ""));
      }
      values[best.order[k]] = v;
    }
    return fill(best.value, values, rules);
  }

  /** A text with its own white space kept around the translated words; the text itself when nothing fits. */
  function translate(text) {
    if (lang === "en" || text == null) return text;
    var s = String(text);
    var core = squash(s);
    if (!core || !/[A-Za-z]/.test(core)) return s;
    var out = translateCore(core);
    if (out === null) return s;
    var lead = /^\s*/.exec(s)[0], tail = /\s*$/.exec(s)[0];
    return lead + out + tail;
  }

  /**
   * The sentences t() has already put in the reader's language. The page's own translation would read one again as if
   * it were English and match it against a pattern: "henüz" became "saenüz" (ux review 14 of ADR-361 §5.35 step 24).
   * A text that holds one is translated with it held out, as a value is: "“reading toplamı” added to the summary." is
   * still the English sentence around a value, and stayed English while the whole text was left alone (ux review 15).
   */
  var said = [];
  function remember(out) {
    if (!out || out.length < 8 || said.indexOf(out) >= 0) return;
    said.push(out);
    if (said.length > 400) said.splice(0, 100);
  }
  var HOLD_OPEN = "\uE000", HOLD_CLOSE = "\uE001";
  /** The text with each sentence t() already said put aside behind a mark, and what was put aside; null for none. */
  function holdSaid(value) {
    var found = [];
    for (var i = 0; i < said.length; i++) if (value.indexOf(said[i]) >= 0) found.push(said[i]);
    if (!found.length) return null;
    found.sort(function (a, b) { return b.length - a.length; });
    var text = value, kept = [];
    for (var j = 0; j < found.length; j++) {
      if (text.indexOf(found[j]) < 0) continue;
      text = text.split(found[j]).join(HOLD_OPEN + kept.length + HOLD_CLOSE);
      kept.push(found[j]);
    }
    return { text: text, kept: kept };
  }
  function putBack(text, kept) {
    return text.replace(/\uE000(\d+)\uE001/g, function (m, k) { return kept[Number(k)]; });
  }
  /** A text with sentences of the reader's language in it: the rest translated whole, else sentence by sentence. */
  function translateHeld(held, original) {
    var out = translate(held.text);
    // The whole text is taken only where it kept every sentence put aside and left none of its English words: a
    // pattern "{0} layers could not be asked." read "(a sentence) Some" as its value, and in Arabic dropped the
    // sentence (round 15). Otherwise each sentence is translated alone.
    if (out === held.text || !keptWhole(out, held)) {
      // A sentence put aside ends with its own full stop, inside its mark: the mark ends a sentence too, and stays
      // with its own part (ux review 16: in the separator it left an unclosed mark that showed on the page).
      var parts = held.text.split(/((?<=[.!?\u2026\uE001])\s+)/);
      for (var i = 0; i < parts.length; i += 2) {
        var one = translate(parts[i]);
        // A fragment is taken only where it left none of its English: "Open it in Map Viewer." read "Aç: it in…".
        if (one !== parts[i] && keptWhole(one, { text: parts[i], kept: [] })) parts[i] = one;
      }
      out = parts.join("");
    }
    var back = putBack(out, held.kept);
    return /[\uE000\uE001]/.test(back) ? original : back;
  }
  function keptWhole(out, held, own) {
    for (var k = 0; k < held.kept.length; k++) if (out.indexOf(HOLD_OPEN + k + HOLD_CLOSE) < 0) return false;
    own = own === undefined ? ownWords() : own;
    var english = held.text.replace(/\uE000\d+\uE001/g, " ").match(/[A-Za-z]{3,}/g) || [];
    var left = " " + out.replace(/\uE000\d+\uE001/g, " ").replace(/[^A-Za-z]+/g, " ") + " ";
    // A word the reader's language writes in its own sentences is not English left behind: "1 grup" was a value too
    // short to be put aside, and "grup" read as English sent the whole Turkish sentence back (ux review 17).
    for (var i = 0; i < english.length; i++)
      if (left.indexOf(" " + english[i] + " ") >= 0 && !(own && own[english[i].toLowerCase()])) return false;
    return true;
  }
  /** Every word of three Latin letters or more in the reader's language's own sentences, made once. */
  var own = null;
  function ownWords() {
    if (own || lang === "en") return own;
    var all = root.GRATICULA_I18N && root.GRATICULA_I18N[lang];
    return all ? (own = wordsOf(all)) : null;
  }
  function wordsOf(all) {
    var set = Object.create(null), english = Object.create(null), keys = Object.keys(all);
    for (var i = 0; i < keys.length; i++) {
      var k = keys[i].toLowerCase().match(/[a-z]{3,}/g) || [];
      for (var j = 0; j < k.length; j++) english[k[j]] = true;
    }
    for (var m = 0; m < keys.length; m++) {
      var v = typeof all[keys[m]] === "string" ? all[keys[m]].replace(/\{\d+[^{}]*\}/g, " ").toLowerCase().match(/[a-z]{3,}/g) || [] : [];
      // A word the English keys use too ("form", "web") stays English to this test: it cannot tell which it is.
      for (var n = 0; n < v.length; n++) if (!english[v[n]]) set[v[n]] = true;
    }
    return set;
  }
  /** What the page writes for a text: translated around what t() already said in it. */
  function translateText(value) {
    var held = said.length ? holdSaid(String(value)) : null;
    return held ? translateHeld(held, String(value)) : translate(value);
  }

  /** For a script that builds a sentence itself: t("{0} of {1}", a, b) in the reader's language. */
  function t(key) {
    var values = Array.prototype.slice.call(arguments, 1);
    var w = lang === "en" ? null : words();
    var template = w && w.exact[key] !== undefined ? w.exact[key] : null;
    if (template === null && w && /\{\d+\}/.test(key)) {
      var all = root.GRATICULA_I18N[lang];
      template = all && typeof all[key] === "string" ? all[key] : null;
    }
    var out = fill(template === null ? key : template, values.map(String));
    if (template !== null && out !== key) remember(out);
    return out;
  }

  /** A sentence of the server's in the reader's language, which the page's own translation then leaves alone. */
  function say(text) {
    var out = translate(text);
    if (out !== text) remember(out);
    return out;
  }

  // ------------------------------------------------------------------------------------------------ the page itself
  var written = typeof WeakMap === "function" ? new WeakMap() : null;

  /**
   * A list's name cell is marked whole, but only its name is a person's words: the cell's own text and its link, bold
   * name, name button or description. The rest of it — "1 layer", a type, "Stopped" — is ours, and stayed English in
   * every language until 2026-12-13.
   */
  var NAME_TAGS = { A: 1, B: 1, STRONG: 1, CODE: 1 };
  function nameInCell(element, cell) {
    if (element === cell) return true;
    for (var e = element; e && e !== cell; e = e.parentNode) {
      if (NAME_TAGS[e.nodeName]) return true;
      // A button there is ours ("Owner only") unless it is the row's name.
      if (e.nodeName === "BUTTON") return e.classList.contains("rowname");
      if (e.classList && (e.classList.contains("svcdesc") || e.classList.contains("gtile") || e.classList.contains("who")))
        return true;
    }
    return false;
  }

  function leftAlone(element) {
    for (var e = element; e && e.nodeType === 1; e = e.parentNode) {
      if (SKIP[e.nodeName]) return true;
      // A hint is ours even inside a person's words (a name cell's "off: nobody can sign in with it") — unless the hint
      // itself is marked as a person's words: a form's or a tool's description is drawn as a hint (D-652, ux review 2).
      if (e.classList && e.classList.contains("hint") && e.getAttribute("translate") !== "no") return false;
      var no = e.getAttribute("translate");
      if (no === "no") return e.nodeName === "TD" && e.classList.contains("name") ? nameInCell(element, e) : true;
      if (no === "yes") return false;
      if (e.isContentEditable && e.getAttribute("contenteditable") !== null) return true;
    }
    return false;
  }

  function doText(node) {
    var parent = node.parentNode;
    if (!parent || parent.nodeType !== 1) return;
    if (leftAlone(parent)) { if (!isValue(parent)) noteName(node.nodeValue); return; }
    var value = node.nodeValue;
    if (written && written.get(node) === value) return;
    // The window's title cannot be marked, and a form's is its name and nothing else.
    if (parent.nodeName === "TITLE" && names[squash(value)]) return;
    var out = translateText(value);
    if (out === value) return;
    // An option with no value attribute has its words for a value, and those are what a form or a script sends:
    // "Point" became "Nokta" on its way to the server. The English is kept as the value before the words change.
    if (parent.nodeName === "OPTION" && !parent.hasAttribute("value")) parent.setAttribute("value", parent.text);
    node.nodeValue = out;
    if (written) written.set(node, out);
  }

  var drawnNames = typeof WeakMap === "function" ? new WeakMap() : null;
  function doAttributes(element) {
    if (leftAlone(element.nodeName === "TEXTAREA" ? element.parentNode : element)) return;
    for (var i = 0; i < ATTRIBUTES.length; i++) {
      var name = ATTRIBUTES[i];
      if (name === "label" && element.nodeName !== "OPTION" && element.nodeName !== "OPTGROUP" && element.nodeName !== "TRACK") continue;
      var value = element.getAttribute(name);
      if (!value) continue;
      // What was written here is not read again: "Not defterlerinde ara" is a sentence of ours that fits the pattern "Not {0}".
      var had = drawnNames && drawnNames.get(element);
      if (had && had[name] === value) continue;
      // A tooltip that is a name and nothing else, as a cut title's is.
      if (names[squash(value)]) continue;
      var out = translateText(value);
      if (out === value) continue;
      if (drawnNames) { if (!had) drawnNames.set(element, had = {}); had[name] = out; }
      element.setAttribute(name, out);
    }
    for (var d = 0; d < DRAWN.length; d++) {
      var drawn = element.getAttribute(DRAWN[d]);
      if (!drawn) continue;
      var shown = translateText(drawn);
      if (shown !== drawn) element.setAttribute(DRAWN[d] + "-t", shown);
      else element.removeAttribute(DRAWN[d] + "-t");
    }
  }

  function doTree(top) {
    if (!top) return;
    if (top.nodeType === 3) { doText(top); return; }
    if (top.nodeType !== 1 && top.nodeType !== 9 && top.nodeType !== 11) return;
    noteNames(top);   // before the attributes: a row's check box comes before the name it says
    if (top.nodeType === 1) { if (leftAlone(top)) return; doAttributes(top); }
    var doc = top.ownerDocument || top;
    var walker = doc.createTreeWalker(top, 1 | 4, {
      acceptNode: function (n) {
        if (n.nodeType === 1) {
          if (SKIP[n.nodeName]) { if (n.nodeName === "TEXTAREA") doAttributes(n); return 2; }
          return n.getAttribute("translate") === "no" ? 3 : 1;
        }
        return 1;
      }
    });
    var n;
    while ((n = walker.nextNode())) {
      if (n.nodeType === 3) doText(n); else doAttributes(n);
    }
  }

  function watch() {
    if (lang === "en" || !words()) return;
    // A page whose own words are a person's (a form's questions) asks for each of ours with t() instead.
    if (document.documentElement.getAttribute("data-i18n") === "manual") return;
    doTree(document.documentElement);
    sheetWords();
    root.addEventListener && root.addEventListener("load", sheetWords);
    if (typeof MutationObserver !== "function") return;
    new MutationObserver(function (records) {
      // A page may turn translation off while it shows something in another language of its own choosing.
      if (document.documentElement.getAttribute("data-i18n") === "off") return;
      for (var i = 0; i < records.length; i++) {
        var r = records[i];
        if (r.type === "childList") { for (var j = 0; j < r.addedNodes.length; j++) doTree(r.addedNodes[j]); }
        else if (r.type === "characterData") doText(r.target);
        else if (r.type === "attributes" && r.target.nodeType === 1) doAttributes(r.target);
      }
    }).observe(document.documentElement, { childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ATTRIBUTES.concat(DRAWN) });
  }

  /**
   * Words a style sheet writes itself — `content: "Select all"` — are out of the observer's reach. Each such rule is
   * written again, translated, in a sheet of our own placed after the page's: same selector, so it wins by order.
   * Run once the sheets are in, and again when the page has loaded in case one came late.
   */
  function sheetWords() {
    var css = [];
    function walk(rules, wrap) {
      for (var i = 0; i < rules.length; i++) {
        var r = rules[i];
        if (r.cssRules && r.media) { walk(r.cssRules, "@media " + r.media.mediaText); continue; }
        if (!r.style || !r.selectorText) continue;
        var content = r.style.getPropertyValue("content");
        var m = /^"((?:[^"\\]|\\.)*)"$/.exec(content || "");
        if (!m || !/[A-Za-z]{2}/.test(m[1])) continue;
        var text = m[1].replace(/\\(.)/g, "$1");
        var out = translate(text);
        if (out === text) continue;
        var rule = r.selectorText + " { content: " + JSON.stringify(out) + "; }";
        css.push(wrap ? wrap + " { " + rule + " }" : rule);
      }
    }
    for (var i = 0; i < document.styleSheets.length; i++) {
      var sheet = document.styleSheets[i];
      try { walk(sheet.cssRules, ""); } catch (e) { /* a sheet from elsewhere does not let us read it */ }
    }
    // A constructed sheet, adopted after the page's own. A <style> element written here is inline style, which the
    // pages' Content-Security-Policy refuses, so in every language but English these words stayed English (UX review
    // 48). A constructed sheet is not in document.styleSheets, so the walk above never reads its own output back.
    if (typeof CSSStyleSheet !== "function" || !("adoptedStyleSheets" in document)) return;
    try {
      if (!ownSheet) ownSheet = new CSSStyleSheet();
      ownSheet.replaceSync(css.join("\n"));
      if (document.adoptedStyleSheets.indexOf(ownSheet) < 0) document.adoptedStyleSheets = document.adoptedStyleSheets.concat([ownSheet]);
    } catch (e) { /* a browser that cannot build one keeps the sheets' own words */ }
  }
  var ownSheet = null;

  // A dialog the browser draws says the page's words too.
  function wrapDialogs() {
    if (lang === "en") return;
    ["alert", "confirm", "prompt"].forEach(function (name) {
      var original = root[name];
      if (typeof original !== "function") return;
      root[name] = function (message) {
        var args = Array.prototype.slice.call(arguments);
        if (args.length) args[0] = translate(message);
        return original.apply(root, args);
      };
    });
  }

  /** Keeps a choice of language for this browser and shows the page in it. "auto" follows the organization's again. */
  function setLanguage(code) {
    try {
      if (!code || code === "auto") root.localStorage.removeItem(STORE);
      else if (LANGUAGES[code]) root.localStorage.setItem(STORE, code);
    } catch (e) { /* storage refused: the choice lasts this page */ }
    root.location.reload();
  }

  function chosen() {
    try { return root.localStorage.getItem(STORE) || "auto"; } catch (e) { return "auto"; }
  }

  /** The number style kept for this browser: comma, dot, space, or "auto" for the organization's default. */
  function numberStyle() {
    var kept = null;
    try { kept = root.localStorage && root.localStorage.getItem(NUMBERS); } catch (e) { kept = null; }
    return kept && NUMBER_STYLES[kept] ? kept : "auto";
  }

  /** The style numbers are written in: the reader's, else the organization's, else "auto" for the language's own. */
  function numberStyleInForce() {
    var mine = numberStyle();
    return mine !== "auto" ? mine : ORG.numbers || "auto";
  }

  function setNumberStyle(style) {
    try {
      if (!style || style === "auto" || !NUMBER_STYLES[style]) root.localStorage.removeItem(NUMBERS);
      else root.localStorage.setItem(NUMBERS, style);
    } catch (e) { /* storage refused: the choice lasts this page */ }
    root.location.reload();
  }

  /** The locale numbers are written in, or null for the browser's own (English with no choice made: as before). */
  function numberLocale(style, language) {
    if (NUMBER_STYLES[style]) return NUMBER_STYLES[style];
    if (language === "en") return null;
    return language === "ar" ? "ar-u-nu-latn" : language;
  }

  root.GraticulaI18n = {
    lang: lang, languages: LANGUAGES, t: t, say: say, name: function (text) { if (lang !== "en" && text) noteName(text); }, translate: translate, _translateText: translateText, _keptWhole: keptWhole, _wordsOf: wordsOf, setLanguage: setLanguage, chosen: chosen,
    numberStyle: numberStyle, setNumberStyle: setNumberStyle, organization: ORG,
    _compile: compile, _fill: fill, _match: match, _names: names, _numberLocale: numberLocale, _readNumber: readNumber
  };

  /** Every select marked data-language-pick: the choices, the reader's current one, and a change that keeps it. */
  function wirePickers() {
    var pickers = document.querySelectorAll("select[data-language-pick]");
    for (var i = 0; i < pickers.length; i++) {
      var select = pickers[i];
      if (select.getAttribute("data-wired")) continue;
      select.setAttribute("data-wired", "1");
      var auto = document.createElement("option");
      auto.value = "auto";
      // Not choosing is the organization's language when it has one (ADR-351), and the browser's otherwise.
      auto.textContent = ORG.language ? t("Organization default ({0})", LANGUAGES[ORG.language]) : t("Browser's language");
      select.appendChild(auto);
      for (var code in LANGUAGES) {
        var option = document.createElement("option");
        option.value = code;
        option.textContent = LANGUAGES[code];
        // A language's own name is the same in every language.
        option.setAttribute("translate", "no");
        option.setAttribute("lang", code);
        select.appendChild(option);
      }
      select.value = chosen();
      // The organization has chosen: the select shows its language and cannot be changed (owner, 2026-12-16).
      if (ORG.language) {
        auto.textContent = t("Set by the organization ({0})", LANGUAGES[ORG.language]);
        select.value = "auto";
        select.disabled = true;
      } else committed(select, setLanguage);
    }
    var numberPickers = document.querySelectorAll("select[data-number-pick]");
    for (var n = 0; n < numberPickers.length; n++) {
      var pick = numberPickers[n];
      if (pick.getAttribute("data-wired")) continue;
      pick.setAttribute("data-wired", "1");
      var own = document.createElement("option");
      own.value = "auto";
      var plain = numberLocale(ORG.numbers || "auto", lang);
      own.textContent = ORG.numbers
        ? t("Organization default ({0})", NUMBER_SAMPLES[ORG.numbers])
        : t("Default ({0})", ownNumber.call(1234.5, plain || undefined));
      pick.appendChild(own);
      for (var style in NUMBER_SAMPLES) {
        var sample = document.createElement("option");
        sample.value = style;
        sample.textContent = NUMBER_SAMPLES[style];
        sample.setAttribute("translate", "no");
        pick.appendChild(sample);
      }
      pick.value = numberStyle();
      committed(pick, setNumberStyle);
    }
    refocus();
  }

  /**
   * A choice that reloads the page is made when the reader has made it, not on every step towards it (ux review
   * 2026-12-14): an arrow key on a closed select changes it, and reloading then took the reader off the select after
   * one step. A pointer's choice is applied at once; a key's when Enter is pressed or the reader leaves the select.
   */
  function committed(select, apply) {
    var keyed = false;
    var pending = false;
    var go = function () {
      if (!pending) return;
      pending = false;
      // The reloaded page puts the cursor back on this select, when it has an id to be found by.
      if (select.id) { try { root.sessionStorage.setItem(REFOCUS, select.id); } catch (e) { /* refused: no refocus */ } }
      apply(select.value);
    };
    select.addEventListener("keydown", function (event) {
      if (event.key === "Enter") { go(); return; }
      if (event.key !== "Tab" && event.key !== "Escape") keyed = true;
    });
    select.addEventListener("pointerdown", function () { keyed = false; });
    select.addEventListener("change", function () {
      pending = true;
      if (!keyed) go();
    });
    select.addEventListener("blur", go);
  }

  /** After a reload a choice caused, the cursor goes back to the select it was made in, once that is on screen. */
  function refocus() {
    var id = null;
    try { id = root.sessionStorage.getItem(REFOCUS); root.sessionStorage.removeItem(REFOCUS); } catch (e) { id = null; }
    if (!id) return;
    var tries = 0;
    (function look() {
      var select = document.getElementById(id);
      // A profile is drawn after the page loads; its card is hidden until then.
      if (select && select.offsetParent !== null) { select.focus(); return; }
      if (++tries < 30) root.setTimeout(look, 100);
    })();
  }

  /**
   * A number the code writes "however the page writes numbers" — toLocaleString() with no locale, or "en-US", which
   * scripts name so that a sentence reads the same under test — is written in the reader's number style. A locale a
   * script names for a reason of its own (a dashboard widget's format) is kept. Display only: no script reads a number
   * back from the page's text, and a typed number is read by ntParseNumber, which takes either mark (ADR-312).
   */
  function numbersInStyle() {
    var locale = numberLocale(numberStyleInForce(), lang);
    if (!locale) return;
    var mine = function (locales) { return locales === undefined || locales === "en-US" ? locale : locales; };
    var own = Number.prototype.toLocaleString;
    Number.prototype.toLocaleString = function (locales, options) { return own.call(this, mine(locales), options); };
    if (root.Intl && root.Intl.NumberFormat) {
      var Format = root.Intl.NumberFormat;
      var Styled = function NumberFormat(locales, options) { return new Format(mine(locales), options); };
      Styled.prototype = Format.prototype;
      Styled.supportedLocalesOf = Format.supportedLocalesOf;
      root.Intl.NumberFormat = Styled;
    }
  }

  /**
   * A date the code writes "in the browser's language" — toLocaleDateString(undefined, …) — is written in the
   * reader's chosen one, or a German page said "Dec 12, 2026" in an English browser. Numbers have a choice of their
   * own (numbersInStyle).
   */
  function datesInLanguage() {
    // Arabic dates keep the digits every other number on the page is written in.
    var locale = lang === "ar" ? "ar-u-nu-latn" : lang;
    var D = Date.prototype;
    ["toLocaleDateString", "toLocaleTimeString", "toLocaleString"].forEach(function (name) {
      var own = D[name];
      D[name] = function (locales, options) {
        return own.call(this, locales === undefined ? locale : locales, options);
      };
    });
  }

  if (typeof document === "undefined") return;
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", wirePickers);
  else wirePickers();
  document.documentElement.setAttribute("lang", lang);
  numbersInStyle();
  if (RIGHT_TO_LEFT[lang]) document.documentElement.setAttribute("dir", "rtl");
  if (lang !== "en") {
    // The words are loaded before the page's own scripts run, so nothing is drawn in English first.
    var me = document.currentScript && document.currentScript.src;
    var base = me ? me.replace(/i18n\.js(\?.*)?$/, "") : "";
    document.write('<script src="' + base + "locales/" + lang + '.js"><\/script>');
    wrapDialogs();
    datesInLanguage();
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", watch);
    else watch();
  }
})(typeof globalThis !== "undefined" ? globalThis : this);
