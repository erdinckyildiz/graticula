# Localization

Graticula's pages are shown in English, Turkish, German, Spanish, Hindi or Arabic. A reader chooses the language under
the account menu, under sign-in or in My profile, and the number format in My profile; otherwise the organization's
default from Organization › Settings › General is used, and with none, the browser's language. The decisions and their
reasons are [ADR-349](adr/ADR-349-the-interface-in-the-reader-s-language.md) and
[ADR-351](adr/ADR-351-an-organizations-default-language-and-number-format.md).

## How a page is translated

`wwwroot/i18n.js` is the first script of every page. It loads `locales/<lang>.js` and translates what the page shows:
text, and the `title`, `placeholder`, `aria-label` and `alt` attributes. It translates the page when it is drawn and
again whenever it changes.

- **Keys.** The key is the English text, with runs of white space made single.
- **Values.** Where a value is written into the text, the key holds a placeholder, `{0}`. So `Nothing in ${name} yet.`
  is the key `Nothing in {0} yet.`
- **Arabic.** In Arabic the page is drawn right to left (`dir="rtl"`).

Code needs no change to be translated. Two rules keep it translatable:

1. **Write a sentence as one text, with its values inside it.** Do not split a sentence into pieces around markup.
   The translator sees each piece separately, and some word orders cannot survive being cut up.
2. **Mark what a person wrote with `translate="no"`.** This covers item titles, names, a form's questions and any
   other user content. Nothing inside the marked element is translated.

Style sheets say `margin-inline-start`, `padding-inline-end`, `text-align: start` and `inset-inline-start`, never
`left` or `right`. `tests/studio-js/i18n.test.js` fails if a physical property comes back.
`python tools/logical-css.py` rewrites any it finds.

## Adding or changing words

Run these after changing any text a reader sees:

```sh
python tools/i18n.py extract     # gather every English text into locales/catalog.json
python tools/i18n.py coverage    # how many of them each language has
python tools/i18n.py missing tr  # the texts Turkish lacks, with where each is used
python tools/i18n.py build       # make locales/<lang>.js from locales/<lang>.json
python tools/i18n.py check       # fail on a translation that invents a value or is empty
python tools/i18n.py dropped tr  # list translations that leave a value out, for a reader to look at
```

### Translation rules

- **Where to edit.** Translators edit `locales/<lang>.json`. Never edit the generated `.js` file.
- **Values.** A translation may move `{0}` but must keep it — unless the value is English grammar rather than
  content: the `s` of `item{1}`, an `is`/`are`, an `a`/`an`. Then the translation leaves it out, usually with a plural
  choice on the number. `dropped` lists every such case.
- **Two plural forms.** Choose a form by a number with `{0#one|other}`.
- **More plural forms.** Languages with more forms name them:
  `{0#zero=…|one=…|two=…|few=…|many=…|other=…}`.
- **Missing translations.** A text with no translation is shown in English.

## Writing code that stays translatable

The page is translated where it stands, so:

- **Never compare the shown text with English.** `el.textContent === "Waiting…"` is false in Turkish. Keep what you
  mean beside the words, in a flag or a `data-` attribute. `i18n.test.js` fails on such a comparison.
- **Mark what a person wrote.** Item titles, folder, layer, field, group and member names get `translate="no"`. In a
  list's name cell (`<td class="name" translate="no">`) only the cell's own text, its link, bold name, `code`, `.rowname`
  button and `.svcdesc` stay as written; the rest of the cell — counts, types, states — is translated.
- **Give an `<option>` a `value`.** One without it sends its words; `i18n.js` writes the English into `value` before
  translating, but an explicit value is clearer.
- **Prefer whole sentences.** A sentence glued from English pieces (`${n === 1 ? "is" : "are"}`) cannot be translated
  well. A value that is itself one of our words in lower case (*this month*, *6 places*), or a whole sentence of ours
  (*Not saved yet.*), is translated where it stands; a verb or a pronoun is not.
- **A capitalised value is left as written**, because it is usually a name. When you join one of our own capitalised
  words into a sentence (a place's label, a provider's name), pass it through `GraticulaI18n.t(word)` first. A
  sentence whose only word between values is a short one (`${a} at ${b}`) is not extracted; write it out
  (`${a} at the address ${b}`).
- **Dates** written with `toLocaleDateString(undefined, …)` follow the chosen language. **Numbers** written with
  `toLocaleString()`, `toLocaleString("en-US")` or `new Intl.NumberFormat()` follow the reader's number style (the
  user menu's *Numbers*). Name another locale only when the number's format is the user's own setting, as a dashboard
  widget's is. Never read a number back from the page.
- **Right to left.** Write `margin-inline-start`, `inset-inline-end`, `text-align: start`. A four-value `margin` or
  `padding` whose right and left differ keeps a side, too. `python tools/logical-css.py` converts them;
  `i18n.test.js` fails on them.

## Terms and tone

| Language | Address | Buttons | Terms |
|---|---|---|---|
| Turkish | *siz* | imperatives (*Kaydet*) | *katman* (layer), *detay* (feature), *öğe* (item) |
| German | *Sie* | infinitives (*Speichern*) | Esri's German terms (*Feature-Layer*, *Webkarte*) |
| Spanish | *usted* | infinitives (*Guardar*) | Esri's Spanish terms (*capa de entidades*) |
| Hindi | *आप* | polite imperatives | technical loanwords in Devanagari (लेयर, फ़ील्ड) |
| Arabic | — | verbal nouns (*حفظ*) | Modern Standard Arabic, Esri's Arabic terms (طبقة معالم) |

These terms were chosen on 2026-12-13 and are INFERRED. They await the owner's confirmation (ADR-349 §5.7).

## What is never translated

- The ArcGIS-compatible REST surface: its messages, field names and errors.
- The server's logs.
- Code, SQL, field and file names, and product names.
- This repository's documents.
