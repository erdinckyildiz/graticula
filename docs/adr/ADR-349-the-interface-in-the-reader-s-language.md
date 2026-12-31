# ADR-349 — The interface in the reader's language: Turkish, German, Spanish, Hindi and Arabic

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-12-13 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

Until 2026-12-13 every word Graticula's pages show was English, written in the code where it is used: about 7,900
distinct texts and 55,000 running words across seven pages and sixty scripts, `console.js` alone holding half of them.
Dates and numbers already followed the browser's language. The form app (`forms/fill.js`) was the one exception: it
carried its own Turkish for its own words since ADR-300 §5.12, chosen by the form's language or the browser's.

The owner asked on the evening of 2026-12-13: *"graticulanın farklı dil destekleri var mı? yoksa eğer türkçe almanca ve
ispanyolcayı koyabilir miyiz? içerideki her texti bir dil dosyasında tutarsak işlem daha kolay olur sanki."* Then, the
same night: *"tüm çevirileri bitir. benden cevap bekleme. sen tamamını çevir"*, *"benden cevap alamadığın yerlerde benim
yerime cevap ver"*, and that translations may be checked through claude.ai or OpenAI. Later the same night: *"Elin
değmişken hintçe ve Arapça da ekle"* and *"Arapçada yön de önemli sanırım"* — Arabic is written right to left, and a
page in it must be turned, not only translated.

What is decided here is how a page comes to say its words in another language, what is never translated, and how the
translations are kept whole as the code changes.

## 2. Alternatives considered

### Alternative A — Keys in the code (`t("content.empty")`), every text moved by hand

**Argument for.** The conventional shape (i18next, ICU MessageFormat): an identifier per message, the English in a
file like the others, the code calling `t()` everywhere. Every message is found by a search for `t(`; nothing is
translated that was not asked for.

**Argument against.** It is a rewrite of every line that writes a word — 7,900 texts, a large part of them built from
pieces in template literals with markup between them — and every one is a chance to break a screen that works. It is
weeks of change to code whose tests are its only guard, for a result the reader cannot tell from B's.

### Alternative B — The English as the key, translated where it is shown (chosen)

**Argument for.** The English text is already a unique enough name for itself (gettext's choice). A small script loaded
first on every page translates what the page shows: every text node, and the title, placeholder, aria-label and alt a
person reads, when it is drawn and whenever it changes (a `MutationObserver`). A text built with values is matched by a
pattern (`Nothing in {0} yet.`), and the values are carried into the translation in that language's order. No screen's
code changes to be translated, and English is the page exactly as it was.

**Argument against.** A piece of a sentence split by markup (`Nothing in ` · **name** · ` yet.`) is translated piece by
piece, which some word orders do not survive. Text a person wrote that happens to equal an interface text would be
translated too, unless it is marked. A script that compares a node's text with an English string would see the
translation. And the observer costs something on every change of the page.

### Alternative C — A server-side page per language

**Argument for.** Nothing runs in the browser to translate.

**Argument against.** Almost every word here is drawn by script after the page loads; the server never sees them.

## 3. Counterarguments to the preferred option

The fragment problem is real and is met in two ways: the extractor gives the translator each fragment with where it is
used, and the guide asks for the fragments to be translated so that they read correctly *in the order the page joins
them*. Where a sentence cannot be made to read that way, its code is the place to fix it, by writing it as one text with
values — which is a change to one sentence, not to the screen.

Text a person wrote is protected by marking it `translate="no"`, the HTML attribute made for exactly this, which the
observer obeys for the element and everything in it. The form app's questions, title, choices and answers are marked.
Item titles and names elsewhere are not yet all marked (condition 3).

## 4. Evidence

- `tools/i18n.py extract`, run 2026-12-13: 7,896 texts, 54,980 running words; 1,390 of them with values.
- `tests/studio-js/i18n.test.js`: exact keys, patterns with values in another order, a value glued to a word
  (`membership{1}` is `memberships`), plural choices by the language's rules, and every translation file keeping the
  values of its keys.

## 5. Decision

1. **The key is the English**, white space made single. A value written into it — `${…}` in a template, or a string
   joined with `+` — is `{0}`, `{1}` … in the order written. A translation may move values and may choose a form by a
   number with `{0#one|other}`, using the language's own plural rules (`Intl.PluralRules`).
2. **`i18n.js` is the first script of every page.** It chooses the language — the reader's choice kept in this browser
   (`graticula-lang`), else the first of the browser's languages that Graticula has, else English *(since ADR-351 the
   organization's default sits in that order, and since 2026-12-16 it comes first —
   [ADR-351](ADR-351-an-organizations-default-language-and-number-format.md) §5.3)* — and loads
   `locales/<lang>.js` before the page's own scripts run, so nothing is drawn in English first. It then translates text
   and the read attributes as they are drawn and changed, and the browser's own `alert`, `confirm` and `prompt`.
3. **Nothing a person wrote is translated.** `translate="no"` leaves an element and its contents alone (a
   `translate="yes"` inside it is translated again); inputs' values, `textarea`, `code`, `pre`, scripts and styles are
   never touched. **The ArcGIS-compatible REST surface stays English** — its messages, field names and errors are read
   by clients that compare them — and so do the server's logs and the repository's documents.
4. **Languages:** English, Turkish (`tr`), German (`de`), Spanish (`es`), Hindi (`hi`) and Arabic (`ar`). A reader
   chooses one under the account menu or under sign-in, or *Browser's language*. *(Since 2026-12-14 the organization
   may set a default that comes before the browser's, and a member chooses in My profile too —
   [ADR-351](ADR-351-an-organizations-default-language-and-number-format.md). Since 2026-12-16 the account menu and
   the sign-in page no longer ask — [ADR-357](ADR-357-the-language-is-chosen-in-settings-only.md).)*
4a. **Arabic is drawn right to left.** `i18n.js` sets `dir="rtl"` on the page, and every style sheet says start and end
   rather than left and right (`margin-inline-start`, `text-align: start`, `inset-inline-start`), which in a
   left-to-right page mean exactly what the physical properties meant, so English is drawn as before.
   `tools/logical-css.py` made the change; `i18n.test.js` fails if a physical one comes back. Left physical on purpose:
   centring by `left: 50%`, animations, positions a script computes from the pointer or the map, and the map library's
   own sheet — a map is not turned.
5. **The words live in `wwwroot/locales/`:** `catalog.json` (every English text, with where it is used), and per
   language `<lang>.json`, the source a translator edits, and `<lang>.js`, generated from it by `tools/i18n.py build`.
   `tools/i18n.py coverage` says how many of the catalog's texts each language has, and `check` fails on a translation
   that drops or invents a value.
6. **The form app keeps ADR-300 §5.12:** a form that names its language keeps it. Its page's own words follow the
   reader's language, and translation is turned off (`data-i18n="off"`) while the form names a language that is not the
   reader's. Its built-in Turkish stays. Its service worker keeps `i18n.js` with the shell and a language's words the
   first time they load, so a form opened offline speaks the language it spoke online.
7. **INFERRED (the owner delegated these on 2026-12-13 and was asleep; listed for confirmation):** the forms of
   address — Turkish *siz*, German *Sie*, Spanish *usted*; the glossary in `D:/temp/i18n/GUIDE.md`, carried into
   `docs/localization.md`, which follows the terms of Esri's own localized ArcGIS where it has one (Turkish *detay* for
   feature, German *Feature-Layer*, Spanish *capa de entidades*); English as the key rather than identifiers; and that
   the translations were made and checked by Claude agents, not by a person who speaks the language natively.

## 6. Consequences

- **State.** None in the catalogue and none on the server. The words are static files under `wwwroot/locales/`; the
  reader's choice is `graticula-lang` in their own browser's storage, node-independent by being in the browser.
- A text added to the code in English is shown in English in every language until `extract` finds it and a translation
  is written. CI's `registers-check`-style guard is `i18n.test.js`: it does not fail on a missing translation (English
  is a correct, if untranslated, page) but it does fail on a broken one.
- A screen's code that compares text it reads back from the page with an English string will see the translation. Such
  code is a defect in any case (the page's text is for people). **Six were found on 2026-12-13** — Scene's analysis put
  "N placed." over its own failure, the service page lost its *Service name* fact, Add's rail could not tell *All your
  content* from the root folder, the stream page stayed on *Waiting for observations*, and two status lines never
  cleared. Each now keeps what it means beside the words (a flag, a `data-` attribute), and `i18n.test.js` fails on a
  script that compares `textContent` with an English literal.
- **An `<option>` with no `value` attribute has its words for a value**, and a form or a script sends them: a new
  hosted layer's geometry would have reached the server as *Nokta*. `i18n.js` writes the English into `value` before
  it changes the words, for every option, including those a script makes later.
- **A sentence the code builds from English pieces** — `${n} item${n === 1 ? "" : "s"}`, `${count === 1 ? "is" :
  "are"}`, `${"it"/"them"}` — has values that are English grammar rather than content. A translation may leave such a
  value out (`tools/i18n.py dropped` lists every one, about a hundred per language, for review), and a value that is
  itself one of the page's words in lower case — *this month*, *6 places* — is translated where it stands. A value that
  is a verb or a pronoun the translation could not absorb still reads as English in the middle of the sentence; those
  sentences are the ones to rewrite in the code with one key per form when a reader reports them.
- **A capitalised value is left as written**, because it is far more often a name — a layer, a connection, a model —
  than one of the page's words. So a script that joins one of the page's own capitalised words into a sentence (a
  place's label, a provider's name) passes it through `GraticulaI18n.t` first, and a list of words that each stand
  alone (a member's roles) puts each in an element of its own. A list joined with *and* is written out whole, one
  literal per combination, because the join is English grammar no catalogue holds.
- **Numbers are written in a style the reader chooses, apart from the language** (owner, 2026-12-14: *"Sayılar için
  nokta ile mi ayrılır virgülle mi seçeneğini bir yere koyalım"*). The user menu's *Numbers* has *As the language
  writes them* (the default), *1,234.5*, *1.234,5* and *1 234,5*, kept in this browser as `graticula-numbers` beside
  the language. `i18n.js` gives `Number.prototype.toLocaleString` and `Intl.NumberFormat` that style wherever a
  script names no locale or names `en-US` — which scripts name so that a sentence they build reads the same under
  test — and keeps a locale a script names for a reason of its own (a dashboard widget's format). Arabic's digits
  stay Latin (`ar-u-nu-latn`), as its dates' do. English with no choice made is the browser's own, as before.
  A plural is chosen from the number as written in that style, so *1.000 Elemente* is a thousand. Display only: no
  script reads a number back from the page, and a typed number is read by `ntParseNumber`, which takes either mark
  (ADR-312), so the choice changes nothing that is stored or sent. *(Moved out of the user menu on 2026-12-14, by owner
  decision: a member chooses it in My profile, over the organization's default in Organization › Settings › General —
  [ADR-351](ADR-351-an-organizations-default-language-and-number-format.md).)*

## 7. Assumptions this decision rests on

- A MutationObserver over the whole document, matching each changed text against an exact map and a few patterns found
  by a word of their own, is cheap enough on the largest screens (Content with hundreds of rows). **The matching is
  measured** (2026-12-13, Node, all 8,534 catalogue texts with values filled in): about 1 µs a text that has a
  translation and 2 µs one that has none, after 12–18 ms to compile a language once per page. The observer's own cost
  on a full Content list in a browser is condition 2. A language file is 0.8–1.3 MB as written and travels brotli-
  compressed (Hindi, the largest, 456 KB on the wire), revalidated by its ETag rather than fetched again.

## 8. Dependencies

ADR-300 (the form app's language), ADR-187 (the reader's choices kept in this browser).

## 9. Revisit triggers

- A language whose word order the fragment approach cannot serve on an important screen.
- The observer measured as a cost a reader notices.

## 10. Dissent

None recorded. The owner chose the outcome and delegated the means.

## Conditions

1. **Every text translated in the five languages, and the translations reviewed.** `tools/i18n.py coverage` at the
   catalog's full count for `tr`, `de`, `es`, `hi` and `ar`, and each language read by a reviewer who did not write it.
   **PARTLY DISCHARGED 2026-12-13.** Coverage is full: 8,611 of 8,611 in each language, `check` clean. Each language
   was then read by a reviewer that had not written it — a separate model agent, not a person — on a sample of 200
   (130 short labels, 70 sentences, drawn with a fixed seed): Turkish 8 corrected, Spanish 8, Arabic 9, Hindi 10,
   German 15 (4–7.5 %), all applied. The faults were local — calques, a fragment that did not join, a plural the
   translator had not made a choice, one Arcade function name translated — and none of the reviewers asked for a wider
   re-translation. **What is open:** the other 8,398 texts in each language have been read only by the model that
   wrote them, and no reviewer was a native speaker. The owner reads Turkish; the other four want a person.
2. **The observer's cost measured** on Content with its full list and on Map Viewer, against the same screens in English.
   **DISCHARGED 2026-12-31.** Measured in Chrome at 1440 × 900 on the local fixture, the median of four loads after a
   first one, the page 0.8 seconds past its last request. Content drew its ten rows of 1,223 items on a page of 4,400
   elements:

   | Screen | Script, English | Script, Turkish | Script, Arabic | Main thread, English | Turkish | Arabic |
   |---|---|---|---|---|---|---|
   | Content | 31 ms | 327 ms | 296 ms | 451 ms | 707 ms | 768 ms |
   | Map Viewer | 32 ms | 113 ms | 116 ms | 137 ms | 246 ms | 246 ms |

   So a translated Content costs a quarter to a third of a second once, at the load, and Map Viewer a tenth. About 35 ms
   of it is making the patterns and 7 ms reading the 1.4 MB of words; the rest is the page's own texts, most of them in
   dialogs that are not open. A page that translated a dialog when it opens would save most of it; it was not done.
3. **What a person wrote is marked `translate="no"` wherever it is drawn:** item titles and names, layer and field
   names, group and member names, a map's and a dashboard's own text.
   **DISCHARGED 2026-12-31.** It was not so, and was tested by a canary: every name on a set of items — a group, a
   service, its layer, fields and values, a map with its bookmarks and pop-up, a form, a folder, a member — was given a
   false translation in the page's words, and every screen was then searched for one. The first pass found them on every
   item page: a layer called *Settings* was read in the reader's language, and Server's limits were saved to the name as
   the page showed it, so a service whose name is one of our words could not be given a limit in Turkish. 230 places are marked
   now. A sentence cannot be marked around the name in it — a check box's *Select roads*, a window's title — so `i18n.js`
   keeps the names the page has marked and leaves them alone inside a sentence. The canary is silent on 45 addresses of
   Studio and Server, on every dialog their buttons open, on Map Viewer with a pop-up, Scene Viewer, the form and its
   designer, and on the fixture's own dashboards, experiences, stories, workflows, notebooks and knowledge graphs, whose
   own texts were made the canary. A cell of somebody's table is left alone and is not kept as a name, because its
   *open* or *minutes* is our word elsewhere.
4. **Every screen seen in each language** for words that do not fit, fragments that do not read, and English left over;
   in Arabic also for what the logical properties did not turn (icons that point a direction, a script's own
   positions, a phone's sheets).
   **PARTLY DISCHARGED 2026-12-13.** Studio's Content, Map Viewer, Groups, Members and Organization › General were
   shot in all six languages at 1440 and 390 and read by a UX review, whose verdict was *rework* with fifteen findings.
   Fixed and shot again: the map's status line in the wrong word order (a pattern was chosen by the first word that
   pointed to it, not the most specific one), words a style sheet writes itself (*Select all*), the role line under
   a member's name, Groups' heading broken inside its one word with the switcher clipped in Arabic, the map's tab
   labels, the language picker hard to find for a reader who cannot read the page (a globe, and *Language* in English
   beside the translated word), the Turkish dotted *İ* in the wordmark, Hindi's line height, typed text's direction in
   Arabic, and the drawers, switches and map controls that opened from the wrong side in Arabic. After the fixes no
   English is left on those screens but names, product names (Studio, MCP, Claude) and the fixture's own model names,
   and no script errors. ~~**What is open:** Scene, Dashboards, the form app, the Server pages and the dark theme have
   not been shot in any of the five.~~
   **DISCHARGED 2026-12-31.** 43 addresses of Studio, Server, System, the form app and the viewers were shot in all five
   languages at 1440 and 390, and in German and Arabic in the dark theme, each measured for clipped words, a page wider
   than its window and English left in it, and read by eye on contact sheets. Beside it every English text of those
   screens and of the dialogs their buttons open — 4,067 — was put through each language's words by a script, which finds
   what a picture does not show. What was wrong and is not any more:
   - **154 texts had no words**: the privileges' descriptions, which the server says; halves of a sentence around a name
     drawn as code; the ten once-only jobs a machine runs, shown by their internal names even in English.
   - **Half-translated sentences.** A short pattern — *Share {0}* — took a whole English sentence as its value. One of
     fewer than 24 letters no longer takes a value that reads as English prose, and a text of several of our sentences is
     read sentence by sentence.
   - **The form app's words inside a question** — *Use my location*, *Clear*, *Latitude* — were English in German,
     Spanish, Hindi and Arabic: a question is marked as its author's words, and only Turkish had its own. The value an
     acknowledged answer holds stays the form's own and is not translated.
   - **Widths**: Security was 587 pixels wide on a phone in Spanish (410 in English), Members' count fell off the page in
     Spanish and German, and Status broke *Kacheln* and *Karolar* inside the word.
   - **Arabic**: the bar's back arrow, the arrow between an old and a new value, and an experience's Previous and Next
     view pointed against the line of reading.

   What a machine finds here is a missing word, not a clumsy one; that is condition 1's.
