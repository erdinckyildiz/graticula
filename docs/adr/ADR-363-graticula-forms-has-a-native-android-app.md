# ADR-363 — Graticula Forms has a native Android app

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — the server half is measured (§4); the app is a first slice, and how far a second form renderer drifts from the first is not yet measured (condition 1) |
| **Decided** | 2026-12-19, by owner decision (§1) |
| **Supersedes** | [ADR-287](ADR-287-a-form-is-an-xlsform-filled-online-or-off.md) Alternative G, in part |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

---

## 1. Context

The owner, 2026-12-19: *"android için bir forms app yapalım. graticula forms. sonra onunla giriş yapıp gösterelim."* —
Graticula Forms gets an Android app, and a person signs in with it.

The occasion was a measurement on a production ArcGIS Enterprise the same day (portal 2026.1): a member whose user type
is Viewer opened a survey shared with everyone in the Survey123 field app for Windows and was refused at sign-in with
*"You do not have sufficient user level to access this application"*, while the same survey took the same member's
answers in the Survey123 web app and took an anonymous person's answers in both. Graticula's answer to that is
[ADR-362](ADR-362-graticula-forms-takes-survey123s-shape.md) §5.24 on the web; the owner wants it shown in an app.

[ADR-287](ADR-287-a-form-is-an-xlsform-filled-online-or-off.md) Alternative G rejected a native mobile app: *"a second
product with two app stores, two codebases or a cross-platform framework"*, where an installed web page does what a form
needs. Asked on 2026-12-19 which of three shapes the app takes — a native shell around the existing web form, a fully
native app, or the web form installed as a Trusted Web Activity — **the owner chose the fully native app**, against this
session's recommendation of the shell. That choice is the decision this record carries; the rest is how.

## 2. Alternatives considered

### Alternative A — A fully native app: sign-in, list and the form itself in Kotlin (chosen, by the owner)

**Argument for.** It is what Survey123's field app is, and what a person comparing the two expects: native controls,
native camera and location, a form that opens without a page load, storage the operating system does not evict. It is
the only shape in which the app is a product rather than a frame around one.

**Argument against.** The form renderer and the XLSForm expression language exist once already, in
`wwwroot/forms/fill.js` and `xlsform-eval.js` (about 9,300 lines together). A second renderer drifts from the first
wherever nobody holds them together, and each new question type is built twice.

### Alternative B — A native shell around the web form (recommended by this session, not chosen)

**Argument for.** Sign-in, the list of forms and the outbox in Kotlin; the form itself is the server's page in a
WebView. One renderer, one expression language, and the web form's offline service worker already works.

**Argument against.** Inside the frame it is the web form, and it looks like one. The owner chose A.

### Alternative C — The web form installed as a Trusted Web Activity (not chosen)

**Argument for.** Almost no Kotlin; Play Store distribution of the existing page.

**Argument against.** Sign-in and the list look like the website, because they are. It is ADR-287's PWA with a store
listing, which ADR-287 already has without one.

## 3. Counterarguments to the preferred option

**"Two renderers will disagree, and the disagreement lands on data."** A relevance rule that hides a question in one
client and shows it in the other writes different rows from the same form. That is the strongest objection and it is not
answered by care. It is answered by a shared corpus — the same forms, the same answers, the same expected visibility,
validity and calculated values, run against both evaluators (condition 1). Until that exists the app must refuse what it
does not understand rather than guess (§5.6).

**"Graticula is a server."** ADR-287 §3 already answered this for Forms: the owner asked for it in so many words, and
most of the server half exists. The app adds no server behaviour but one built-in OAuth client (§5.3).

**"A second build toolchain in a .NET repository."** Gradle, the Android SDK and a JDK are now needed to build one
directory. Nothing in the server's build or tests depends on them, and CI does not build the app yet (condition 2).

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| A form's whole model is one JSON document a client can read | `GET /forms/{id}/form.json` answers `format: graticula-form/1` with the question tree, choice lists and the publication (layers, columns, submit URLs) | measured 2026-12-19 on the local fixture |
| A public form's model is readable without signing in | the same request with no token answered 200 | measured 2026-12-19 |
| A client finds forms with ArcGIS's item search | `/sharing/rest/search?q=type:"Form"` answers the forms the caller may open, public ones to anybody | measured 2026-12-19 |
| A native app can sign in with OAuth code + PKCE and a custom scheme | the built-in `fieldmaps` client signs ArcGIS Field Maps in through `arcgis-fieldmaps://auth/` (migration 30s, ADR-076); `code_challenge_method=S256` is enforced on exchange | [OAuthEndpoints.cs](../../src/Graticula.Host/OAuthEndpoints.cs), measured with Field Maps 2026-11-08 |
| The app, signed in as a Viewer, fills in and sends a form shared with everyone | on the dev server, the emulator (Android 15) sent *Android field check* as a Viewer: the rank stored as `litter,lights,paint`, a `repeat_count` of 2 gave two species rows (Oak, Pine), `created_user` the Viewer's name. The file picker was not exercised | measured 2026-12-20 on dev |
| The app reads a list from a CSV uploaded with the form | on dev, a public form with `select_one_from_file trees.csv` filtered by a zone: the emulator showed Oak and Birch for North and *Pine, Scots* (a quoted CSV cell) for South, and the record stored `zone=north`, `tree=oak`, `created_user` the Viewer's name | measured 2026-12-21 on dev |
| The app sends a line, an area, a scanned code, a drawing, an annotated picture and a recording | on a local server, the emulator (Android 15) sent two test forms; the layers answered with `paths` of three points, a closed `rings` of three points, the code, and the attachments `photo.jpg`, `sketch.png`, the annotated JPEG at 960 × 1280, `sign.png` and a playable `.m4a` | measured 2026-12-31 on a local server |
| Survey123's field app refuses a Viewer at sign-in | *"You do not have sufficient user level to access this application"*, Windows field app, portal 2026.1 | measured 2026-12-19 on a production portal (not named) |

## 5. Decision

1. **Graticula Forms has a native Android app** (owner, §1), application id `com.graticula.forms`, in this repository at
   `clients/android-forms/`. *(INFERRED (a), **CONFIRMED 2026-12-19 by the owner, asked directly**: the location. A second repository would be a second product's
   release cycle; one directory beside the server keeps the server's form model and the app in the same commit.)*
2. **Kotlin and Jetpack Compose, minimum Android 8.0 (API 26).** *(INFERRED (b), **CONFIRMED 2026-12-19 by the owner, asked directly**. Compose is Android's current UI
   toolkit; API 26 covers the devices still sold and the field devices still in use.)*
3. **Sign-in is OAuth 2.0 authorization code with PKCE (S256) in the system browser**, through a built-in client
   `graticula-forms` whose only redirect is `graticula-forms://auth/` (migration 157), as Field Maps signs in. The app
   never sees a password, so a portal that signs its members in through an identity provider (ADR-089) works unchanged.
   **A person may also continue without signing in**, and then sees and fills only forms shared with everyone.
   *(INFERRED (c), **CONFIRMED 2026-12-19 by the owner, asked directly**: the anonymous path. Survey123's field app has it too.)*
4. **The app reads the same form model as the web form** — `form.json`, `graticula-form/1` — and writes the same
   records the same way: `applyEdits` to each layer's `submitUrl`. It adds nothing to the server's form surface.
5. **A Viewer fills in a form shared with everyone, signed in** — the server already decides this (ADR-362 §5.24); the
   app does not second-guess it, and shows the server's sentence when a form is refused.
6. **A form the app cannot render is not opened.** The first slice renders text, integer, decimal, range,
   `select_one` (with `likert`), `select_multiple`, date, time, dateTime, note, acknowledge, geopoint (the device's
   own position), image (camera or gallery) and `signature`, calculate, hidden and the metadata questions, groups, and
   repeats nested to any depth (each item a row of its repeat's layer under its parent's GlobalID, an item nobody
   answered not sent — the owner's 2026-11-09 rule for `fill.js`); with `required`, `relevant`, `constraint`,
   `calculation`, `default`, `readonly`, `choice_filter`, `${name}` in labels and hints, and `count()`/`sum()` over a
   repeat. A form using anything else lists what the app does not have yet and offers the web form instead — never a
   form with questions silently missing. *(INFERRED (d), **CONFIRMED 2026-12-19 by the owner, asked directly**: the slice and the refusal.)*
7. **Answers are kept on the device.** An unsent submission is kept in the Outbox and sent when asked; a form opened
   once opens again with no connection. *(INFERRED (e), **CONFIRMED 2026-12-19 by the owner, asked directly**.)*
8. **No store listing and no release yet.** The app is built from source; how it is signed and distributed is its own
   decision when it is (condition 3).
9. **The app speaks the device's language**, its own words keyed by their English text as `fill.js`'s `t('…')` are,
   English and Turkish first; a form's own text is in the form's languages, picked by the device's language and the
   form's default. *(INFERRED (g), **CONFIRMED 2026-12-19 by the owner, asked directly**: Turkish first, the owner's language; Studio's other four follow — condition 5.)*
10. **Barcodes are read on the device with CameraX and ZXing**, not with Google's code scanner, so a device without
   Google Play services reads them too; the answer can always be typed. ZXing stays in `Barcodes.kt`. *(INFERRED (h), 2026-12-31, **CONFIRMED the same day by the owner**.)*
11. **Lines and areas are drawn on a small map of the app's own** (a Compose canvas in Web Mercator), with no map
   library: a tap adds a point, two fingers move the map, and buttons zoom, undo and clear, so drawing needs no
   dragging. **It loads tiles only when the form's `basemap` names OpenStreetMap or OpenTopoMap**; otherwise it draws
   a grid of longitude and latitude with a scale, which also works offline. This differs from the web form, which
   falls back to OpenStreetMap when a form names nothing. Tiles seen are kept seven days; there is no download of an
   area for offline use. *(INFERRED (i), 2026-12-31, **CONFIRMED the same day by the owner**.)*
12. **A drawing is sent as PNG and an annotated picture as one flattened JPEG**, its longest side 1280 pixels unless
   the form's `max-pixels` says otherwise, as `fill.js` does. *(INFERRED (j), 2026-12-31, **CONFIRMED the same day by the owner**.)*
13. **The app records sound itself**, as AAC in an MP4 file (`.m4a`), asking for the microphone when *Record* is
   pressed; a refusal says so and leaves *Choose a file*. A form without `max-duration` stops a recording at ten
   minutes. *(INFERRED (k), 2026-12-31, **CONFIRMED the same day by the owner**.)*
14. **The list of forms is kept on the device** for the next time there is no connection, and is removed at sign-out.
   *(INFERRED (l), 2026-12-31, **CONFIRMED the same day by the owner**. The app said that forms opened before still open, and showed none.)*

## 6. Consequences

**Positive.** A person sees Graticula Forms as an app on a phone, signs in through their organisation's own sign-in
page, and a Viewer fills in a public form there — the case Survey123's field app refused.

**State.** One built-in row in `oauth_app` (migration 157), shared by every node and every organisation; the codes and
refresh tokens the app is issued are the existing OAuth rows. Nothing at runtime on a node. On the device: the chosen
organisation, the tokens, each opened form's `form.json` and the Outbox and Sent submissions, in the app's private storage.

**Negative.** A second renderer and a second expression evaluator, which will drift until condition 1 holds them
together. A Gradle toolchain beside the .NET one. Every question type ADR-287 built is now owed a second time, and
until it is paid the app refuses forms the web fills in (§5.6). It was paid on 2026-12-31 (condition 4); the next type is owed twice again.

## 7. Assumptions this decision rests on

- `graticula-form/1` is stable enough for a client outside the server's own page to read it. Today its only reader is
  `fill.js`, shipped with the server, so a change to the format needs nobody's agreement; from now it needs the app's.

## 8. Dependencies

[ADR-287](ADR-287-a-form-is-an-xlsform-filled-online-or-off.md) (the form model), [ADR-362](ADR-362-graticula-forms-takes-survey123s-shape.md)
§5.24 (the Viewer rule), [ADR-076](ADR-076-oauth-for-registered-apps.md) (OAuth for registered apps).

## 9. Conditions

1. **A shared expression corpus** — forms, answers, and the expected relevance, validity and calculated values — run
   by the server's tests against `xlsform-eval.js` and by the app's unit tests against its evaluator, so the two
   cannot disagree unseen. **DISCHARGED 2026-12-20:** `tests/forms-corpus/expressions.json`, 191 expressions — 146 of
   them JavaRosa's own vectors as `XlsformEvaluatorExpectedResultsTests` already copied them, 45 worked out by hand for
   this product (answers by `${name}`, `.`, repeats, comma-separated multi-select) — read by
   `tests/studio-js/forms-corpus.test.js` (the web's evaluator, in CI's studio-js job) and by `CorpusTest.kt` (the
   app's, in CI's android job). It found the app wrong on 11 the first time it ran, and every one was the app's:
   a multi-select answer with commas was not read (`selected`, `count-selected`, `selected-at`), `substr()` clamped
   a negative index instead of counting from the end, `substring()` did not round as XPath does, and `number()` took
   `1.1e6` and `Infinity`, which XPath's Number does not. It also found the app **writing** a multi-select answer
   with spaces where `fill.js` and Survey123 write commas, so the same form's records differed by the client that
   sent them; the app now writes commas and sends a draft kept with spaces as commas. One expectation was mine and
   wrong — `sum()` over an empty answer, which the specification counts as 0 — and was corrected in the corpus, not in
   either evaluator.
2. **CI builds the app** and runs its unit tests. **DISCHARGED 2026-12-20:** CI's `android` job (JDK 21, the
   project's Gradle wrapper, `testDebugUnitTest assembleDebug`), run when `tools/ci-changes.py` reports a change under
   `clients/android-forms/`, `tests/forms-corpus/` or the workflows.
3. **Signing and distribution** (a release APK, a store listing, or neither) decided by the owner before any build is
   handed to anyone outside the project.
4. **The question types the web has and the app does not** are listed in this record and burned down; §5.6's refusal
   is the bridge, not the destination. **DISCHARGED 2026-12-31:** the app refuses no question type `fill.js` renders.
   Added 2026-12-20: `rank` (Survey123's Ranking, as `fill.js` draws it: an untouched order is no answer, Move up and
   Move down are buttons), `audio`, `video` and `file` (a file from the device, and for `video` the camera's
   recording, sent as the row's attachment) and `repeat_count` (the items follow the count, 0 to 200, and are sent
   answered or not, as `fill.js` sends them). Added 2026-12-21: `select_one_from_file` and
   `select_multiple_from_file`: the app downloads each CSV the form names with the form and keeps it inside the form's
   JSON on the device, so the list is there offline; a list that is not uploaded or cannot be read is a reason the app
   gives for not opening the form. Added 2026-12-31, by §5.10 to §5.13:
   - `barcode` — the camera, or typed. Codes the tests generate are decoded in `MediaTest`; on the emulator the
     virtual camera read a QR code. **Its limit, measured:** ZXing did not read a small (version 1) QR code tilted by
     about 10 degrees or more, and read it held level. Not tried with a real camera.
   - `geotrace` and `geoshape` — the app's own map, the device's position, or typed coordinates.
   - `image` with `draw` or `annotate`, and `audio` recorded in the app up to the form's `max-duration`.
   What was sent was compared with the web: the functions of `fill.js` that make the geometry, the stored points, the
   picture sizes and the file names were run in Node on the inputs the app's unit tests use, and gave the values those
   tests expect. On the emulator (Android 15) against a local server, one form sent a scanned code, a three-point line
   and five attachments, and a second sent an area as a closed ring with a repeat's own position; the rows were read
   back from the layers.
5. **The app's words in Studio's other languages** — German, Spanish, Arabic (right to left) and Hindi — as
   [ADR-351](ADR-351-an-organizations-default-language-and-number-format.md) gives the website. **PARTLY DISCHARGED
   2026-12-31:** every word of the app is in all five languages (`Strings.kt`); a key Studio's catalogue already
   translates takes Studio's words, the rest were translated for the app, and `StringsTest` fails a language that
   lacks a key or drops one of its `{n}`. **The app was looked at on the emulator on 2026-12-31 in Arabic, German,
   Spanish, Hindi and Turkish**: the welcome screen, the list online and offline, the menu and its question, a form's
   page with a draft, an outbox and a sent record, a filled form with every question type, and the screen after
   sending. The app has no settings screen. The open scanner, a recording in progress, sign-in and the refusals were
   not looked at in the five languages. Corrected from that: a form's text ignored the device's language when the
   form named it as `Deutsch (de)`; the map's credit covered its scale right to left; a moment was written in Arabic
   digits beside counts in Latin ones; a number typed with a decimal comma was refused; the Arabic words for the Outbox
   differed between screens, and *Sent* read as *date of sending*; the status bar's icons were dark on the blue bar;
   the heading after sending lost its centring on two lines; and an empty strip stood above the keyboard. What is open: the German, Spanish, Arabic and Hindi words that are the
   app's own were written by a session and **no native speaker has read them**.

## 10. Revisit triggers

- The two evaluators disagree on a form someone used.
- An iOS app is asked for: the choice between a second native app and a cross-platform toolkit is then due.

## 11. Dissent

This session recommended Alternative B (§2) on the strength of one renderer, and records that it was overruled rather
than persuaded. The owner gave no reason at the time; the one this session read into the choice, and the owner confirmed when asked, *(INFERRED (f), **CONFIRMED 2026-12-19 by the owner, asked directly**)* — the app is to
be compared with Survey123's field app, and a web page in a frame loses that comparison — is the stronger one for what
the app is for.
