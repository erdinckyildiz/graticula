# ADR-362 — Graticula Forms takes Survey123's shape, one visible part at a time

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — Survey123's behaviour is read from its public documentation and one public survey's page and item data (§4); the inside of a survey's tabs was first observed on a live portal on 2026-12-18 (§4), after steps 1–5c were built from documentation |
| **Decided** | 2026-12-18, by owner decision (§1) |
| **Supersedes** | — |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

---

## 1. Context

The owner, 2026-12-18: *"Forms'u da ona benzetelim zaten. Yani graticula forms, survey123'e benzemeli."* — Graticula
Forms is to resemble Survey123. Asked the order the same day, the owner chose to do it before Experience Builder's
`survey123` widget ([ADR-361](ADR-361-studio-runs-and-builds-web-experiences.md)), which embeds a survey by its item
id: a widget written against today's Forms would be written twice.

Forms already has much of Survey123's shape. [ADR-287](ADR-287-a-form-is-an-xlsform-filled-online-or-off.md) makes a
form an XLSForm filled online or off; [ADR-353](ADR-353-studio-has-apps-forms-and-dashboards.md) gives it Survey123's
website — a gallery, New form's three ways, and a form page with Overview, Design, Analyze, Data, Collaborate and
Settings. A gap study the same day (§4) compared each part with Survey123's documentation and listed what is missing.
The owner then answered two questions:

- **Keep Graticula's own type keywords** (`Form, Graticula Form, XLSForm`). A form does not carry Survey123's
  `Survey123`/`xForm` keywords or a `Survey2Service` relationship: ArcGIS clients would take it for a Survey123 survey
  and try to open it with Esri's apps.
- **Follow the gap study's order**, most visible to a Survey123 user first: (1) the fill page's look, (2) the share
  link, QR code and embedding, (3) the gallery card's menu, (4) Overview's numbers, (5) the designer's missing
  question types and Appearance panel, (6) the Data table, record panel and `mode=edit|view` links, (7) Analyze's
  charts; then the rest of the list.

## 2. Alternatives considered

### Alternative A — Step by step on the existing Forms, keeping XLSForm as the form *(chosen)*

**Argument for.** Every part Survey123 users see is reached in order, each shipped and reviewed on its own, and nothing
that works today is taken apart. XLSForm stays the one definition of a form, which ADR-287 rests on, and Survey123
Connect users already write XLSForms.

**Argument against.** Survey123's web designer keeps its appearance in its own form JSON, not in the XLSForm; keeping
it in the workbook's settings sheet (§5.1) is ours, and a workbook moved to Survey123 Connect loses it (the columns are
unknown there and ignored).

### Alternative B — Adopt Survey123's web-designer form JSON as the form

**Argument for.** The same document as Survey123's designer, so a survey copied across would keep its look.

**Argument against.** It would replace the XLSForm that every part of Forms — the check, the compiler, the offline
client, the Inbox — reads, and its format is undocumented: reading it from Survey123's web app would break the clean
room (CLAUDE.md §5), and the one public item read (§4) shows a fragment, not a specification.

### Alternative C — A new Forms app from scratch in Survey123's shape

**Argument against.** It throws away the offline client, drafts, Inbox and reports Survey123's own web form does not
have (§4), to copy something whose inside is only partly documented.

## 3. Counterarguments to the preferred option

- *"Resemble" is not measured.* Each step is checked against the cited documentation and reviewed by the ux-designer;
  what cannot be established is listed (§8), not guessed silently.
- *The settings sheet fills with `graticula:` columns.* It already holds `graticula:basemap`, `graticula:thank_you` and
  `graticula:redirect`; the designer writes them, and an author editing the workbook sees what they are.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Survey123's form has a header (text or picture), a description above the questions and a footer below Submit | Web designer documentation | [Style your form](https://doc.esri.com/en/arcgis-survey123/latest/create/web-designer/styleyourform.html) |
| Its theme sets the header's colours, the form's colours and the web page's colour | Same; one public survey's item data read as data carries `header`, `form` and `webpage` colour keys | same page; D:/temp/dash-tools/forms-survey123/survey123-facts.md |
| After a submission the form reloads after a delay (3 s by default), 0 skipping the thank-you, or redirects | Same | same page |
| Survey123's web form has no documented offline mode | Gap study | D:/temp/dash-tools/forms-survey123/gap.md |
| Today's Forms already matches pages, repeats, map questions, attachments, `field:` and `center=` | Gap study, against the code at `1abd8777` | gap.md |

The gap study read only public documentation, one public survey's page as rendered and its item data as data. No
Survey123 JavaScript was read and nobody signed in anywhere.

**Observed live, 2026-12-18.** After step 5c the owner gave access to an organisation's ArcGIS Enterprise 2026.1
portal. The Survey123 website was signed in to with it and every tab of an existing survey was looked at. It was
read-only: nothing was saved, submitted or deleted. The record is
`D:/temp/dash-tools/forms-survey123/observed-2026-12-18.md`, outside the repository because its screenshots show
real people's records. What the screens showed and the documentation had not said:

| Observed | Where it lands |
|---|---|
| The designer has three columns: an icon rail with an **Add** panel of type buttons with icons, grouped (Text, number, date, and time; Choice; Location; Media and files; Note, Page, Group); the form drawn **as it will look**, its questions numbered in a gutter; the chosen question's properties on the right. Undo, Redo, Preview and Save are at the top right. | §5.9 |
| Overview has a **line chart of submissions over time** under its four counts, with a date range, and more below it ("Top participants") | §8 |
| Data is a **map above a table**, with a splitter between them, one tab per layer, a date range, Filter, Report, Export, Open in Map Viewer and a **Form view** toggle | step 6 |
| Analyze has a **Navigation** list of the questions beside one card per question, each with chart types as tabs (Histogram for a date, Word cloud for text, Column · Bar · Pie · Map for a choice), a table under the chart, and *Answered / Skipped* | step 7 |
| The My Surveys card has a thumbnail with a **Records: N** badge, the title, "by owner", and an icon row: Edit, Collaborate, Analyze, Data, Favourite, ⋯ | §8 |

No Survey123 JavaScript was read for any of it.

## 5. Decision

Graticula Forms is brought to Survey123's shape on the existing Forms, in the order of §1, each step a commit reviewed
by the ux-designer. The form stays an XLSForm. Its type keywords stay Graticula's.

### 5.1 The form's appearance is in its settings sheet *(step 1, 2026-12-18)*

Survey123's Appearance panel and its header, description and footer elements are columns of the settings sheet, beside
the thank-you and the redirect *(INFERRED (a): Survey123 keeps them in its designer's own JSON, which Forms does not
have, §2 B)*:

| Column | What it is | Checked |
|---|---|---|
| `graticula:description` | Text above the questions | up to 4,000 characters |
| `graticula:footer` | Text below Submit | up to 2,000 characters |
| `graticula:header_image` | A picture uploaded with the form (`media/`), shown above the title | a picture file's name, no folder |
| `graticula:header_color`, `graticula:header_text_color` | The header's colours | `#rrggbb`; a pair under 4.5:1 is a notice |
| `graticula:accent_color` | The buttons' and links' colour, white text on it | `#rrggbb`; under 4.5:1 with white is a notice |
| `graticula:page_color` | Around the form | `#rrggbb` |
| `graticula:auto_reload` | Seconds after a submission before a new form starts | 0 to 300; not used with `graticula:redirect`, which wins |

A colour hard to read is a notice, not a refusal: the author may mean it and the page still works. The designer has an
**Appearance** tab after Settings, as Survey123's web designer has its Appearance panel, with a colour picker beside each
colour, an upload for the header picture, and the contrast said under the colours — the designer shows the check's
refusals, not its notices, so it says these itself: the header pair and white on the button (4.5:1), links on the page
(4.5:1), the footer's grey on the page (4.5:1), and a colour not written as `#rrggbb`. The header's focus ring is
drawn in the header's text colour, so the header pair covers it. The canvas shows the header's colours and the description. An uploaded picture is given a name of its own
each time, so replacing it cannot change what the published form shows before Save and Publish.

### 5.2 The fill page draws it *(step 1)*

The header takes the theme's colours, with the picture above the title. The title stays the page's heading: Survey123
shows a picture header in place of the title, but a page without its heading is harder to find one's way in
*(INFERRED (b))*. The description and footer are the author's plain text: a blank line starts a paragraph and an http
or https address becomes a link; no other markup *(INFERRED (c): Survey123's are rich text, which would need an HTML
sanitiser this page does not have)*. The theme's colours apply to the light page; a dark page keeps its own, except the
header, whose two colours were checked together *(INFERRED (d))*. The field app's controls — Drafts, Outbox, Inbox,
language — stay in the header, drawn quiet on a coloured one. The thank-you has a check mark, and with
`graticula:auto_reload` it counts down to a new form, says so once, and offers to stay; 0 starts the new form at once.
Any focus, press or key inside the thank-you stops the count as Stay does. The picture fills the form's column as a
banner, cropped rather than shrunk.

**Reviews.** The twenty-fifth review (ux-designer, 2026-12-18) returned *rework* with eight majors: an invisible focus
ring on a coloured header, missing contrast pairs, a countdown that did not stop for someone reaching for Stay, no
`dir="auto"` for right-to-left text, the page's own thank-you kept from translation, a picture narrower than the form,
the appearance settings 1,290 px down the Settings panel, and a raw file input. All eight are repaired as described
above, with the minors (hover, link focus, picker names, wording). The twenty-sixth review confirmed all eight in the
browser and returned *accept with minors*, axe and the state and target-size gates clean on the Arabic phone page. Its
minors are taken: a stale focus-ring warning removed, the stopped countdown said on screen as well, the footer's grey
checked against the page colour, one warning to a line, whole-sentence format messages, the page colour on the
designer's canvas, and dark mode's handling written in the Page colour hint. Not taken: the header picture on the
canvas, which would mean loading the resource there too.

### 5.3 Share this form: link, QR code, embed *(step 2, 2026-12-18)*

Collaborate gains Survey123's *Share this survey* as **Share this form**, below who can fill it in, once the form is
published: the form's address with **Copy link** and **Open**; **Show QR code**, drawn by the QR encoder Studio already
serves (`qrcode.js`, for ADR-201's second-factor keys) as black on white SVG at whole pixels a module, and **Download QR code** as a
PNG; and **Embed in a web page**, an `<iframe>` of the form's page allowed the camera, location and microphone its
questions use, with checkboxes that hide the bar of Language, Drafts and Outbox, the header, the description, the footer
or the colours. Survey123 offers four link targets (web app, field app, Survey123 Mobile, a chooser); Forms has one
client, so one link. A form not shared with everyone is still offered, with a sentence saying who can open it.

The fill page reads what the embed writes, as Survey123's web app reads its link: `hide=` takes `description`, `footer`
and `theme` beside `header`, `navbar` and `offline`, and `autoReload=<seconds>` (its older name `autoRefresh` too)
overrides `graticula:auto_reload`, from 0 to 300; a value out of range is said in the link's notices panel, as every
other link parameter is (ADR-287 §5.10).

`scheme=light` or `scheme=dark` draws the page in that scheme whatever the device prefers: the page that frames it says
which it is, so a device in dark mode does not put a dark form inside a light page *(added 2026-12-18 by ADR-361 §5.34,
UX review 48)*. It is Graticula's own parameter, not Survey123's; any other value is said in the notices panel, and a
link without it follows the device, as before. A framed page also speaks to the page around it, when that page is this
server's: after a record is sent it posts `{ type: "graticula-form-sent", form, kind: "new" | "edit" }` to this origin
only — a frame on another site is never told — and `GraticulaFormFill.unsent()` says whether answers the person entered
are on the page unsent, which an experience asks before it opens another record in the frame. `GraticulaFormFill.discard()`
throws those answers and their saved draft away without asking, because the experience has asked, and
`GraticulaFormFill.submit()` submits as the page's own Submit does, for the experience's *Send answers*. Framed by a
page of this server, a record opened to change or read offers no new form, neither from the draft bar nor on the done
screen, and a new form whose Drafts button `hide=navbar` has taken away offers no *Start a new form*; where Drafts is
hidden, no sentence names it *(UX review 48, second round)*. *Discard this draft* is offered wherever a draft was
reopened, framed or not; for a record opened by its link it discards the draft and loads the page again, so the record
comes back as stored rather than as a new form *(third round)*.

**Which sites may frame it.** Until now no page under `/forms/` could be framed by another site. Survey123 lets any
site frame a public survey; Forms lets the sites the operator names in `Graticula:EmbedOrigins` frame `/forms/{id}` —
the list that already decides who may frame a scene (ADR-275) — and no other site *(INFERRED (e): one rule for every
embed on the server, and an operator who has named no site is not opted in to framing by a form's owner)*. With no site
named, the section says so and offers no code. `/forms/fill.html` is framable with it, because it is the same page:
the form's service worker answers a visit to `/forms/{id}` with its stored copy of `fill.html`, headers and all, and a
frame that loaded once was refused on its second load while that copy refused framing (measured on the fixture).
*(Amended 2026-12-18 by ADR-361 §5.34: this origin may frame `/forms/{id}` too, with or without the operator's sites,
for an experience's Survey123 widget.)*

**Found on the way.** The Studio's word reader (`tools/i18n.py`, ADR-349) skipped regular expressions at the top of a
script but not inside a template's `${...}`, so `/'/g`, `/"/g` or `/\//g` there sent it into a string that never
closed. The last 2,465 lines of console.js were read as one template, and smaller runs of form-designer.js, webmap.js
and webmap-popup-rich.js too: about 220 sentences — folders, backups, reports, the Inbox, scene layers, labels, the
second factor's enrolment — were never in the catalog and were shown in English in every language. The reader now
skips a regular expression inside `${...}` as it does outside, those sentences are translated, and it stops on a
literal that runs over a doc comment or a function, which is what a lost place looks like.

**Reviews.** The twenty-seventh review (ux-designer, 2026-12-18) returned *rework* with four majors: Copy embed code
said it had failed after copying, the embedded form took focus and scrolled the host page 1,317 px down to itself, the
section was half English in Turkish and Arabic (the reader's defect above), and an allowed site's address broke apart in
right-to-left text. Each is repaired: the button is held before the await, a framed page takes no focus when it opens,
the strings are in the five locales, and each site is written in `<bdi dir="ltr">`. Its minors are taken too — Open
drawn as a button, the offline offer among what an embed hides, the bar's label naming what is always there, the QR
code's buttons kept where they were, a hint on the frame's height. The twenty-eighth review confirmed the four in the browser —
the host page kept its scroll and its focus — and returned *accept with minors*: the no-site sentence was still split
around its setting's name and half English (now two whole sentences with the name last), focus left Copy embed code
for the code box (now only when the copy fails), Open sat three pixels off its row, and four older Turkish sentences
read awkwardly. All four are taken.

### 5.4 A card's menu and the favourites *(step 3, 2026-12-18)*

Survey123's My Surveys tile has a Link action and a menu at its lower right with Settings, Delete and Edit Survey Info,
and since June 2024 an Add to Favorites. A gallery card here — Forms, and with it Dashboards and Experience Builder,
which share the gallery (ADR-353) — gains a **⋯ menu** at the end of its actions: **Open the form** and **Copy link** for
a published form (the tile's Link), **Add to favorites** or **Remove from favorites**, and, for an item the reader
manages, **Settings** and **Delete…**. Delete… opens the item's Settings, where delete sits behind its lock, as
Content's row menu does (rowMenu); a second way to delete beside the lock would undo it. Edit Survey Info is the item's
Overview, which the card's title opens, so it is not repeated. The menu is Content's `<details class="menu">`, its
keyboard and its closing already shared.

A third scope, **Favorites**, lists the reader's favourites of the app beside *My forms* and *Shared with me*, from
the list Content's Favorites reads (ADR-202). Survey123 lets favourites be toggled but, as of an idea open in March
2026, not filtered; here they are a scope, as Content's are.

**Reviews.** The twenty-ninth review returned *rework* with two majors. The card's own link style reached into the
menu, so its links were narrow pills beside full-width buttons, with Delete… 20 px from Settings on one line; the
row's rules now reach only the row's links. And on a phone the last card's menu ran off the foot of a page too short to
scroll, Settings and Delete… out of reach — a fault of the shared menu's phone branch, so Content's row menu had it
too: the sheet now opens above its summary when there is more room there and scrolls inside itself when it fits
neither way. Its minors are taken as well: a menu Tab leaves closes (Content's too), ⋯ keeps its place at the row's
end on a phone, and Open the form says it opens a new tab. The thirtieth review measured all five repaired, Content's row
menu with them, and returned *accept with minors*: a phone menu's links are now 44 px as its buttons are, and a sheet
opened above its summary is no taller than the bottom sheet's 60 % of the screen.

### 5.5 Overview counts what the form has collected *(step 4, 2026-12-18)*

Survey123's Overview page opens with the survey's counts — its records, the people who sent them, and when the first
and the last arrived — over a period chosen above them. A form's Overview here gains a **Submissions** panel above the
Form panel: a **Sent in** period — All time, Last 7 days, Last 30 days, Last 12 months — and four counts, **Total
records**, **Participants**, **First submission** and **Last submission**. They are read from the layer Data reads, so
a member given only the Inbox's submissions counts only those, and the panel says so; and not through Data's filter,
because Overview says what the form has and Data and Analyze what the filter keeps. Participants is the number of
distinct `created_user` values, counted from a group-by answer, so no sender's name reaches the page.

**INFERRED (f).** A record sent without signing in is tracked as `anonymous` — the name of the server's own anonymous
principal — and Participants does not count it as a person; a hint under the counts says how many such records there
are. The presets are Survey123-like rather than Survey123's list, and there is no custom range yet: Data's filter has
one.

**Found on the way.** An item's *No summary yet* sentence was a frame with a fragment put into it, so the translation
matched the frame and left the fragment English on every item page in every language; each sentence is now whole. A
form layer without a location was called `table`, a lone lower-case word the translation catalog takes for a value; it
is now *table without a location*.

**Reviews.** The thirty-first review returned *rework* with three majors. The status said the same words for every
period, so a reader who chose another period with the same count heard nothing, and a failed count left the last one
standing; it now names the period, is said only when one is chosen, and says so when the count fails. A date wrapped at
its comma in a quarter of the panel, so each is now a day over its time. And the Turkish hint made a tile's name its
subject; it was rewritten in every language, the Arabic with its count after a colon so no plural is needed. Its minors
were taken too, with one it saw outside the panel: a service's long name widened a phone's page, and now wraps. The
thirty-second review measured them repaired and returned *ship*, with two minors taken: the count shrinks less on a
phone, and the Turkish for *at any time* is *şimdiye kadar*.

### 5.6 The designer's missing types *(step 5a, 2026-12-18)*

Survey123's web designer offers Email, Website, Slider and Page, which the designer's Add did not. They are added:
**Email** and **Website** on the Text shelf, **Slider** on Number and date, **Page** on Structure. And **Rating**, which
wrote a plain `range` that the fill page draws as a slider, now writes `range` with the `rating` appearance — and that
appearance, which drew numbered tiles, now draws stars, as Survey123's Rating does, for a scale of up to ten whole
steps; a longer or finer one keeps its numbers. A form written before keeps what it draws; the designer now calls its
plain range a Slider, which is what it always was.

**INFERRED (g).** XLSForm has no type for an email or a web address (`email` is the filler's own address, a metadata
type), so each is a `text` question with a loose rule — one `@` with a dot after it; a name with a dot, its `http://`
or `https://` optional — and no message. The rule is the mark: the designer knows the question by it, shows it as the
sentence of what it accepts rather than its expression, and takes it away when the type changes; and the fill page
reads it to ask a phone for the keyboard an address is typed on and to say what it wants in the reader's language. A
message written by the designer would have been saved in the author's English. The input stays `type=text`, so what was
typed is kept as typed. A workbook that writes the same rule by hand is shown as an Email too, which is what it is.

**INFERRED (h).** A Page is a group with the `field-list` appearance, and adding one turns on the form's *Show each
group as its own page*, with the status line saying so; without it a page would not be a page. Deleting the last Page
leaves the setting on, and the status line offers no undo for it: the setting is one tick away in Settings. The grid
(Single select grid) and undo/redo, also in the gap list's step 5, are later parts of this step.

**Reviews.** The thirty-third review returned *rework* with five majors, the first of them a claim of this section's
own: Rating "draws stars" was written before anyone looked, and the `rating` appearance drew numbered tiles. It draws
stars now. The others: the designer saved an English message into a Turkish author's form, so the message is now the
fill page's, in its reader's language; a type change left an Email's rule behind; Website refused `www.example.com`;
and the Edit panel showed an Email's regular expression where a sentence of what it accepts belongs. Its minors were
taken — whole translated status sentences, a Page's own empty text, a named star group. The thirty-fourth review
measured them repaired and returned *ship*; of its minors, a new question's first label and its first two choices are
now written in the author's language, and the unchosen star's outline was measured at 3.57:1 on white and 3.9:1 in
dark, above the 3:1 a control needs.

### 5.7 Single choice grid *(step 5b, 2026-12-18)*

Survey123's web designer has a Single select grid: questions as rows, one set of choices as columns. The fill page
already draws one — a group with the `table-list` appearance whose questions share a list (ADR-287 §5.10) — so the
designer's Add gains **Single choice grid** on the Choice shelf, which writes that group with two single-choice rows
over a new three-choice list. The list is shared, so a choice changed in one row is changed in all, and the Edit panel
says so. With a grid or one of its rows chosen, Add offers only **Row**, and says why: the server refuses any other
question inside a `table-list`, and a button that adds something the check then refuses is a button that lies.

**Found on the way.** A shared list's sentence was split around its name, so the translation matched its first words
and the rest stayed English; it is whole now. And a check script's second run in another language was refused
publishing, because the first run's choice list outlived its deleted service as a shared domain with other choices —
the domain behaving as ADR-287 says (one shared domain per choice list, its decision item 11 (c)), the script now naming each run's forms afresh.

**Reviews.** The thirty-fifth review returned *rework* with four majors. A grid's row offered types and appearances
the table ignores — Dropdown was accepted and still drawn as radios — so a row has neither now, and the grid's own panel,
which offered an appearance that would quietly undo it, edits its columns instead. On a phone the row's name scrolled
away with the choices, so it now stays in place as they pass under it; one fieldset per row was weighed and not done,
the thirty-sixth review judging the sticky name enough for four or five columns. And where a new question goes was a
sentence split around its label, so it was half English in Turkish; each case is a whole sentence now, and Add inside a
grid says *Add a row* and offers *Add a question after the grid*, which a grid at the form's end had no way to. A new
grid's first label is its type's name. The thirty-sixth review returned *ship*; of its minors the table's corner stays
with the row names and the sticky edge has a line, and the Turkish sentences quote the label. Not done: a fade showing
there is more to the right, the row names sitting a little above their radios, and a row's error being part of every
radio's name.

### 5.8 Undo and Redo *(step 5c, 2026-12-18)*

Survey123's web designer gained undo and redo in July 2026 (gap list, Design). The designer here had one step of undo,
offered only after a delete. Its top bar now has **Undo** and **Redo** beside Save, and Ctrl+Z and Ctrl+Y (or
Ctrl+Shift+Z) do the same outside a text box; inside one they stay the box's own, taking back what was typed in it, as
every text box does. Every change is remembered, up to a hundred, as the form it was before; typing in one box is one
change until the typing pauses, or an undo would take back a letter. The chosen card stays at its place in the form,
and the panel the author was on stays open. The history lasts while the designer is open: it is not saved with the
form, and Save does not clear it. The delete's own Undo link is kept beside the line that says what was deleted, and it
is the same history: it takes back the delete as the bar's Undo would, so Redo deletes it again. Undoing back to the
form as it was last saved says *Saved* and turns Save off again.

**Reviews.** UX review 37 (2026-12-18) sent this back with three major findings and five minor ones, all verified on the
fixture and fixed:

- In the Type select, Ctrl+Z went to the browser, whose undo reached into the label box the author was not looking
  at. A select has no undo of its own, so the designer's is used there now, and in a checkbox or a slider.
- Ctrl+Z on a card dropped the focus to the top of the page. It now stays on the chosen card.
- The delete's link kept a history of its own. Its restore counted as a new change, so the bar's Undo deleted the
  question again.
- Undoing everything still said *Unsaved changes*.
- In Turkish at 390 px, Save wrapped away from its neighbours. The buttons are now one group; on a phone Undo and Redo
  show only their arrows and keep their names for a screen reader.
- Undo and Redo looked as heavy as Publish. They are now quiet buttons with arrows.
- On a non-Latin keyboard layout the shortcut did nothing. It now falls back to the key's position.
- Two undos in a row said the same sentence, which a screen reader may not read a second time.

**One part of the last finding was not taken.** The review asked that each undo name its change ("Undone: Label of
Number changed"). That needs a name at every place the designer changes the form, about forty, and a wrong name is
worse than none. The sentence instead says how many changes are left ("One change undone. 2 more can be undone."), so
two undos in a row are two different sentences. Review 38 accepted this; naming each change waits for the backlog.

Review 38, the second round, passed it, with every first-round finding measured as fixed. It found three more minor
things, and all three were fixed:

- The delete line was English in every language ("Soru deleted."), which the catalog had never held, because the
  extractor skips a lone lower-case word beside a value. It is now a whole sentence.
- Ctrl+Z in a panel control sent the focus to the card. It now stays on the same control when that control is still
  there.
- Undo, Redo and Save sat in the bar beside the error when the form could not be read. They are now hidden until a
  form is read.

Two points are open: whether NVDA reads the new sentences, and whether the Arabic count wants the dual. Neither was
measured.

### 5.9 The designer in Survey123's three columns *(step 5d, 2026-12-18)*

Seen live (§4), Survey123's designer differs most from this one in structure. It has the tools on the left behind a
rail, the form in the middle drawn as the person filling it in will see it, and the chosen question's properties on
the right. This designer had a list of cards and one tabbed panel, where Edit was one tab among Add, Settings,
Appearance and Preview. The owner chose to do this before step 6: *"Önce tasarımcı"*.

The designer now has three columns:

- **Left:** a rail of three tools, **Add**, **Settings** and **Appearance**, with icons. Its panel closes with ✕ to
  leave the rail alone, as Survey123's does. It starts closed under 1280 px, where three full columns would leave the
  form too narrow, and a tool from the rail opens it again.
- **Middle:** the form, drawn as it will look. It is a sheet as wide as the fill page draws a form, on the page
  colour, under its themed header and description. Each question is numbered in a gutter, and the answer is drawn
  under the label: a box, the choices with their circles or squares, stars, a slider, a map or a drop area. The
  drawing is a picture, hidden from a screen reader; the card's name already says the type. The type and field
  name stay on a small line under each question, which Survey123 does not show; here they say which column an
  answer is kept in.
- **Right:** the chosen question's properties, always open, beside the form; with nothing chosen, they say how to
  choose one.

Each type under Add carries an icon, drawn here from plain shapes. **Preview** leaves the panel for the bar, beside
Undo and Redo, and opens the phone in a dialog. Under 961 px the columns stack: the form, then the properties, then
the tools, with the rail as a row. The page is as wide as the window while the designer is open, where other pages
keep a reading width.

**Kept from before:** the type list and its order, the cards' keyboard model (one tab stop, arrows, Alt+arrows to
move, Delete), and the properties' fields. Survey123's shelf names were not taken: the shelves stay this designer's
own — Text, Choice, Number and date, Location and media, Behind the scenes, Structure.

**Found on the way:**

- The forms gallery's console test still expected the card's links before step 3's ⋯ menu added Settings and Delete.
  CI has not run the console tests since D-398, which is how that went unnoticed.
- In a properties column 300 px wide, a choice's arrows were pushed off the edge, because a fieldset is never
  narrower than its content.

**Reviews.** UX review 39 (2026-12-18) sent this back. It found 5 major and 6 minor findings, and 2 suggestions. The
11 findings and 1 of the suggestions were verified on the fixture and fixed:

- **Under the app bar.** After a scroll, both side columns stuck under the app's own sticky bar. The chosen
  question's heading was hidden.
- **Toolbar over the label.** The chosen card's buttons lay over a long label. They now sit on the card's top edge.
- **Escape in Preview.** Escape did nothing once focus was inside the preview's phone. A key pressed in the frame
  never reaches the dialog, so it is listened for in the frame too.
- **Type names broke mid-word.** In a 266 px tools panel, "Acknowledge" and Turkish "Derecelendirme" broke in the
  middle. The tools column is now 360–400 px.
- **Stored values cut off.** A choice's stored value was cut off at every width.
- **Form squeezed under 1280 px.** Under 1280 px, opening a tool narrowed the form to 277 px. The open tools now
  lie over the form as a drawer beside the rail. A click on the form, or Escape, puts them away.
- **Minor findings and the suggestion taken.**
  - A dead band under the properties is gone.
  - A label in another script now aligns to the sheet.
  - On a phone, Add was at the very end of the page. A sticky *Add a question* button brings it up.
  - The card's buttons now use the rail's icons instead of text glyphs.
  - The slider's knob read as a live control and is now an outline.
  - The canvas border that made the form a card inside a card is gone.

The other suggestion is recorded and not done. The properties' native selects should become the house listbox the
next time the panel is changed for its own sake. It is older than this step.

The second round found six more, all fixed:

- A grid question's dots did not line up under their column headings. The heading and each row now share one
  column template, so they are within 1 px at every width and in both directions.
- Tab out of the drawer left focus on a card under it. Focus leaving the drawer now puts it away.
- A question added from the drawer could land below the screen. The drawer closes and the new card is scrolled to.
- The form's title and description sat on a different edge from the question labels.
- The phone's *Add a question* button was a second primary button. It is now secondary.
- `text-align: match-parent` does not work in Chrome. A label in another script is in `<bdi>` instead of
  `dir="auto"`.

The third round found two, both fixed:

- **Major.** On a phone, Add put focus in the label field of the properties, which sit above the tools in one
  column, so it was off screen. Typing renamed a card nobody could see. The field is now scrolled to the centre.
  The check now asserts that the focused field is inside the viewport, not only that it has focus.
- A coloured title band kept its own 12 px padding, so the title missed the labels' edge, and a Latin title in
  Arabic sat at the band's left. The band now uses the sheet's padding and the title is in `<bdi>`.

### 5.10 Data in Survey123's layout *(step 6a, 2026-12-18)*

Survey123's Data page was observed live (§4): a toolbar, a map over a table with a splitter between them, a tab per
table, and, when a row is chosen with **Form view** on, the record in a panel at the end with arrows to step through
the records. Data now has that shape:

| Part | What it does |
|---|---|
| Toolbar | Refresh, Filter, Report, Export, Hide the map, Open in Map Viewer, Form view, and the count. Filter and Export open under the toolbar. Filter starts open while a filter is set. Report moves focus to the Reports section. |
| Map and splitter | The splitter is a `separator`. Drag it, or use the arrow keys, Page Up/Down, Home and End, to set the map's height between 160 and 720 px. Choosing a point opens its submission. |
| Tabs | One per table, when the form has repeats: the submissions and each repeat's rows, named by the repeat's label. A repeat's table is not filtered, because its rows do not carry the submission's answers. |
| Table | 25 rows a page with Previous and Next. Any column sorts from its heading, with `aria-sort`. The table is newest first until a heading is chosen. Each row's Sent date is a button that opens it. A row clicked with the pointer opens it too. |
| Record panel | Arrows step through the table in its order, across pages, with "N of M". Below them: the form's title; who sent it (or *Somebody who did not sign in*) and when, and when it was last changed if that is later; then every question's answer under its label, with *Not answered* where it is empty; then latitude and longitude. Escape or ✕ closes it, and focus goes back to the row. Under 1100 px the panel sits below the table and is scrolled into view. |

**INFERRED (i).** The record panel reads; it does not change anything. Survey123's panel also has Edit, Delete, Print
and a settings menu. Edit needs the fill page to open an existing record (`mode=edit`), which is step 6b, and Delete
comes with it. Print is not done. *(Edit and Delete since step 6b, §5.11.)*

**INFERRED (j).** The location is shown as latitude and longitude, without the panel's own small map. The map above
already marks the chosen point and brings it into view.

**INFERRED (k).** Form view is on when the page opens. With it off, choosing a row only marks the row and its point.

**Found on the way.** The form's own words in the results were run through the interface's translation. A question
labelled *Height* showed as *Yükseklik* in Turkish, because the catalogue has the word. The table's headings and
cells, the tab names, the record panel and Analyze's question headings and choices are now `translate="no"`.

**Reviews.** UX review 40 (2026-12-18) sent this back with one critical, five major and six minor findings, and
one suggestion. All but the suggestion's related-records half were fixed:

- **Critical.** No table tab was selected on first load, so the tab list was not in the Tab order.
- The panel opened under Reports below 1100 px. Reports now follow the table and its panel. The panel stays beside the
  table down to 900 px.
- Every row's opener had the same name when submissions shared a minute. Rows are now named by place and first answer
  ("Open submission 3 of 30: tree 27"), and so is each step. Ties are broken by `objectid` in the sort's own
  direction, so ascending and descending differ.
- The count and "N of M" were not in the catalogue, and Arabic scrambled them. They are now whole sentences
  ("Submissions: {0}", "Submission {0} of {1}"). The Sent heading is ours, and is translated again.
- The splitter now has buttons ("Make the map shorter/taller"), as WCAG 2.5.7 asks, and a 24 px bar.
- On a repeat's tab the panel's arrows looked active and did nothing. They are now off.
- Minor findings:
  - Escape closes the panel from the table, and closes Filter and Export.
  - Hide the map says `aria-expanded`.
  - A tab change is announced.
  - In the dark theme the row highlight reaches the last cell.
  - The toolbar is in groups, and Filter and Export carry a chevron.
  - The page no longer widens when the panel opens.
  - The map's zoom buttons are 28 px.

Not done, recorded in §8: a repeat's row cannot be traced to its submission yet.

The second round found five more, all fixed:

- **Major.** Stepping through the records announced the opener's label with "Open submission" stripped off. In Turkish
  and Arabic that label had already been translated, so the strip did nothing and a step said a command instead of a
  place. The sentence is now built from the row's own data.
- In RTL the disclosure chevron pointed sideways.
- On a phone, a step scrolled the page away from the panel.
- The "beside the table" announcement was wrong in one column.
- ▲▼ stayed enabled at the height limits.

The third round passed it. Two minor findings remained, both fixed:

- Focus fell to the page when a ▲▼ button turned off at its limit.
- On a phone the panel's bar scrolled under the app's own bar.

### 5.11 A submission opened by its link, and the panel's Edit and Delete *(step 6b, 2026-12-18)*

Survey123's web app opens a submission already sent when its link says `mode=edit` or `mode=view` with `objectId=` or
`globalId=`; its Data panel's Edit opens that link. The fill page now reads the same parameters:

| Parameter | What it does |
|---|---|
| `mode=edit` | Opens the submission with its answers, its repeat rows and the names of its files, as the Inbox opens a record (ADR-300). Submit sends the changed rows back as updates, each with the EditDate it was read at, and new repeat rows as adds. A change made elsewhere in the meantime opens the Inbox's comparison, and *Keep mine* keeps the other change to answers it did not touch. |
| `mode=view` | Opens it to read. Every question is read-only through the lock the Inbox already uses for a repeat row that takes no updates, so each control draws its own read-only state, and a text answer stays in the Tab order. There is no Submit, no Add, and no draft. The map does not move the point. `${mode}` is `view`. |
| `objectId=` / `globalId=` | Which submission. `globalId` wins when both are given. |
| `mode=new` | The default, and says nothing. |

A link that does not fit is said in the link's notice panel, as the other link parameters are (ADR-287 §5.10), and a
new form opens: `mode=edit` with no number, a number with no `mode`, a number that is not a number, and `mode=copy`,
which is Survey123's and not this page's. A submission that is not there, or that the reader may not see, is said in
place of the form, with *Sign in* for a reader who is not signed in and a link to a new form.

The bar above the form says which: *Changing a submission: …* or *Reading a submission: …*, the second without the
accent colour.

In the Data tab's record panel (§5.10), under the form's title:

- **Edit** opens the form on the submission (`mode=edit&globalId=…`) in a new tab. It is there for the owner, and for
  a member who reads the answers through the Inbox.
- **Delete** is the owner's. It asks first, naming the submission's place and the form. Then it deletes the rows of the
  submission's repeats, table by table from the deepest, and the submission last, so no row is left whose parent is
  gone. The table is read again and says *The submission was deleted.*

**A record's changes, and its draft (UX review 48, fourth round, 2026-12-18).** In a record opened by its link, an
answer the person changed counts as a change when it differs from the answer loaded — emptying a stored answer
included. Before, only a changed question that still held a value counted, so an answer emptied kept no draft and
`unsent()` said nothing was waiting. After *Discard this draft* the page opens the record again as stored, says *Draft
discarded. The record is shown as stored.* and puts the focus on its first field. **INFERRED (ao): a record page offers
no *Start a new form*,** framed or not: it turned an edit page into a new response under a `mode=edit` address and left
the record's draft behind, and a new form is a link away (taken in the review, for the owner's confirmation).

**INFERRED (l).** To change a submission, the fill page reads it through the Inbox's view first, when the form has one
and the reader is offered it, and the form's layer second. To read one, it is the other way round. The Inbox's view is
the one members may change records through. The layer is the one the owner reads everything from.

**INFERRED (m).** Edit opens a new tab, so the table stays where it was. Refresh shows the change.

**INFERRED (n).** Delete removes the repeat rows itself rather than relying on the layers' relationship to take them.

**INFERRED (o).** `field:` parameters beside an opened submission are not applied, and are said. They fill a new form;
the submission keeps its own answers.

**INFERRED (p).** A submission is opened by its link only online. An Inbox record kept on the device is the offline way.

**Checked** by `forms_edit_check.py` on the fixture, in English, Turkish and Arabic: 39 checks covering Edit's link,
editing and sending, a change made meanwhile, view, the links that do not fit, a missing number, and Delete with its
repeat rows.

**Reviews.** UX review 41 (2026-12-18) sent it back with no critical finding, three major and eight minor:

- **Major.** View drew a choice question's answer as a disabled radio: the chosen dot at 1.44:1, and the question out
  of the Tab order while the text answers stayed in it. A read-only radio or tick box is now enabled and focusable,
  says `aria-readonly` (on the box, or on a radio's group), and a click or arrow key on it is cancelled. The chosen
  option keeps the accent and the others recede. This holds for every read-only choice, not only in view: a question
  made read-only by the workbook, and an Inbox repeat row that takes no updates, drew it the same way.
- **Major.** The bar named the record "tree 0 · 3", and the 3 read as a count; in Arabic the two parts came out
  reversed. A submission opened by its link is named by its first answer, as the Data table names its row, unless the
  form names its records. The name is isolated (FSI…PDI) in every bar.
- **Major.** A submission that could not be opened was a muted line under *Download for offline use*. It is now an
  outcome in the box the Submitted screen uses, with the heading *This submission cannot be opened* and *Fill in a new
  form* as a button.
- Minor findings fixed:
  - In view, a button that can only be off (Use my location, Clear) and the map's tapping hint are not drawn.
  - *Download for offline use* is not shown with a submission opened by its link.
  - After a change is sent, *Read this submission* leads and *Fill in a new form* follows.
  - Delete's question names the submission by its first answer and when it was sent, not by its place in the sort.
  - `mode=copy` with a number gives one notice, not a second contradicting it.
  - Edit carries the new-tab mark that *Open form* has.
- Not changed:
  - *On the server; cannot be changed here* follows the form's language rather than the reader's, as every word of
    the page does when the form names its language (ADR-349 beside ADR-300 §5.12).
  - That mark does not yet say why (the repeat's `allowUpdates`). This is the Inbox's (ADR-300).
  - The confirm dialogs of Studio are not translated, this one included. That is true of every `confirm()` in Studio.

The second round found three faults in those fixes, all fixed:

- **Major.** `aria-readonly` sat on a question's `fieldset`, a group, where ARIA does not allow it: axe called it
  critical and screen readers ignored it. While its question is read-only the fieldset is a `radiogroup`, still named
  by its legend.
- Edit's new-tab mark wrapped under the word at 1440 px and vanished at 390 px. It is sized as *Open form*'s is.
- The receding option's opacity dimmed the focus ring to 2.58:1. An option with the focus is drawn at full strength.
- The missing submission's sentence is reworded: *There is no submission with that number, or you cannot open it.*

### 5.12 Analyze in Survey123's shape *(step 7, 2026-12-18)*

Survey123's Analyze was observed live (§4): a toolbar with a date range, Filter, Navigation and Print current view;
the questions listed in a panel at the start; one card per question, its chart types as tabs on the card's header, the
chart, a table that can be hidden, and *Answered* and *Skipped*. Analyze now has that shape:

| Part | What it does |
|---|---|
| Toolbar | *Sent in* (all time, the last 7 or 30 days, the last 12 months, as Overview's), Filter, Navigation, Print, and the count. |
| Navigation | The questions as links, beside the cards. A link takes the focus to its card. |
| Card | The question's label, then its chart types as tabs (arrow keys, Home, End; the arrows turn in RTL), the chart, *Answered: N · Skipped: M*, and its table with *Hide table*. |
| Choice | Column, Bar or Pie. Every choice is counted, the ones nobody chose at 0. A multiple choice counts each name in a combination. The pie has seven hues in a fixed order, the dataviz reference's validated palette, and the rest as *Other*, each slice named with its share in a legend. |
| Number | A histogram of at most ten bins (whole-number bins for whole numbers), with the lowest, highest and average. |
| Date | A histogram by day, month or year, whichever suits the span. |
| Text | A word cloud of the forty most frequent words of three letters or more, and the ten most common answers. |

The counts are the server's, of every submission. A histogram and a word cloud are drawn from the answers themselves,
read up to 10,000 submissions; past that the card says so.

**INFERRED (q).** The period is Analyze's own and the filter is Data's. Filter on Analyze opens Data's filter.
Survey123 has one filter on each page.

**INFERRED (r).** Navigation starts closed, so the cards have the page's width. Survey123's starts open.

**INFERRED (s).** A place is not mapped on its card. The card says its answers are on Data's map, which already draws
them. Survey123's choice cards also have a Map tab. It is not done.

**INFERRED (t).** Print prints the cards as they are drawn, with the browser's own print dialog. The toolbar, the
navigation and the table buttons are left out.

**INFERRED (u).** A choice's table stays shown by default. The pie's lighter hues are below 3:1 on white, which the
dataviz reference allows only with visible labels or a table beside them.

**Checked** by `forms_analyze_check.py` on the fixture in English, Turkish and Arabic, at 1440 and 390 px and in the
dark theme: 29 checks.

**Reviews.** The forty-second review returned *rework* with a critical: a date histogram's names ("Jan 2025") wrapped
to "Jan / 2" in 22 px columns. A column now has a short name and the year is said once, under the first column and
where it changes, and which names are shown is measured from the width the row has, so a phone shows every second or
third and a shown one may run into the room of the hidden ones beside it. Its majors: *Skipped* was English in every
language; the navigation covered the cards at 900 px and below; a printed page did not say what it was of; histogram
bins had gaps and no baseline. Print now heads the page with the form's title, the period, the count and when it was
printed; bins touch on a baseline. Its minors were taken: one card per row, as Survey123's; the pie keeps a choice
nobody chose in its legend and takes the theme's hues, so changing theme repaints it; a word cloud leaves out the
commonest words of the five languages, sizes by rank and gives the first three their counts; cards are `h5` under the
navigation's `h4`; a chart panel can be reached by Tab.
The forty-third review measured those repaired and found the navigation still over the cards (its phone rule came
before the rule it overrode), the proportion cell's old flex rule cutting the row's rule short, a focus jump hiding
its heading under the top bar, and a date histogram leaving out the empty months between two answers. All four are
fixed: every period from the first answer to the last is a column, the empty ones at zero. Also from it: a year is not
hidden with its month, a single chart's name is printed once, and Turkish says *Yanıtlanan* in both places. The
forty-fourth found the names still clipped at 390 px, which the measured thinning above repaired.

### 5.13 Overview's submissions over time *(2026-12-18)*

Survey123's Overview draws, under its four counts, a chart of the records sent over the chosen period. A form's
Overview here gains **Submissions over time** under its Submissions panel: one line, the count per day, week or month,
for the period chosen above it. Every period in the span is a point, the empty ones at zero, so a quiet week is seen as
quiet rather than skipped. Hovering the chart shows a crosshair, the nearest point and a tip with its date and count;
**Show as a table** gives the same numbers as a table. The chart is an image named by its heading and its unit; the
table is how a screen reader reads the numbers.

**INFERRED (v).** The unit is chosen from the span: by day up to 62 days, by week (from Monday) up to a year, by month
past that. Survey123 picks its own; ours is not a setting. Periods follow the reader's calendar and time zone.

**INFERRED (w).** ~~The time axis runs left to right in every language, Arabic included.~~ *(Reversed by the
forty-third review; see Reviews below.)* The chart is read from the first 10,000 records of the period, and says so
past that; the counts above it are the server's, of all of them.

**Checked** by `forms_overview_check.py` on the fixture in English and Arabic, at 1440 and 390 px and 1024 px dark:
21 checks.

**Reviews.** The forty-third review sent the chart back with three majors. All time drew nothing for a form whose
submissions were all of one day — one point, no line. Arabic's dates were scrambled ("182026/11/") because the plot
was set left to right and the dates carry right-to-left marks. And the tip ran off a phone's edge. All time is now no
shorter than a week and no earlier than the form was made; one or two points are drawn as dots. The tip is placed by
its own width inside the plot and wraps under 400 px; the dates and the tip keep the page's direction. Its minors: a
week is said as *Week of* in the tip and the summary (the axis keeps the date, the forty-fourth review measured the
longer words overlapping on a phone), the summary gives the period's total, and the tip says *Submissions: N* — a
colon, no plural, which Arabic's counted nouns need.
INFERRED (w) is reversed by that review: Analyze's histograms run in the page's direction, so a timeline that did not
put two directions of time one tab apart. **The time axis runs in the page's direction, right to left in Arabic.**

### 5.14 A form's card: its records, its ways as icons, and a star *(2026-12-18)*

A Survey123 tile says how many records the survey has, names its ways with icons, and since June 2024 marks a
favourite with a star on the tile. A published form's card in the Forms gallery now carries a **Records: N** badge on
its picture, counted through the layer the reader may read (`returnCountOnly`); a reader who cannot read it sees no
badge rather than a wrong zero. The card's ways — Overview, Design, Analyze, Data, Collaborate — each have an icon
beside their word, and **Favorite** is a star button (`aria-pressed`) at the end of the row, so it leaves the ⋯ menu
of §5.4 for forms. Dashboards and Experience Builder keep it in their menu: their tiles in ArcGIS have no star.

**INFERRED (x).** The count is read each time the gallery is opened, four forms at a time; it is not refreshed while
the gallery stays open.

**INFERRED (y).** The words stay beside the icons. Survey123's tile shows icons alone with their names on hover; a
name only on hover is not one a touch screen or a screen reader's user gets as readily.

**Checked** by `forms_gallery_check.py` on the fixture in English and Arabic: 22 checks.

**Reviews.** The forty-fourth review found no blocking fault and four minors, all taken. Collaborate sat alone on a
second line and Tab reached it before the star on the line above; a form's ways are now icon over word in equal
columns, and the star and ⋯ end the last line. The badge's dark scrim vanished on a dark picture and now has a rule
round it. And a count stayed as it was until the page was reloaded; it is read again on each visit.
### 5.15 Ranking *(2026-12-18)*

Survey123 has a Ranking question, and ADR-287 §5.10 refused XLSForm's `rank` (*ordering a list is not in the first
version*). Survey123's public pages say what it is and how it is stored:

- *Question types overview* (`doc.esri.com/en/arcgis-survey123/latest/create/main/question-types-overview.html`):
  *"A ranking question orders a list of choices."* The XLSForm is `rank list_name`; footnote 8 says it is not supported
  in Survey123 Studio or Survey123 Mobile.
- *Multiple choice* (`…/create/main/multiplechoice.html`): *"Rank questions are currently only supported in the field
  app and web app."* *"All values collected in a select_multiple or rank question are saved as a comma-separated list,
  so avoid using commas in the name column of your choice list."* *"The value for a rank question remains empty until
  the choice order is modified by the user. If a default value has been set, the default order is applied unless the
  choice order is modified by the user."*
- The web designer's *Choice* page (`…/create/web-designer/choice.html`): *"The user can select the choices in any
  order, and drag the selected choices to reorder them."* *"The user must rank all available choices before the survey
  response can be submitted."* *"A Reset button is available to clear all rankings."* The designer can also make the
  choices' first order random.

None of them gives the field's length, says what a choice filter does to a ranking, or shows what Analyze draws for one.

**The server.** `rank` is off `RefusedTypes` and in a new set, `FormCatalog.ListTypes` (`select_one`, `select_multiple`,
`rank`): the types that take a list from the choices sheet after them. The checker reads `rank colours` as it reads
`select_multiple colours` — the list must exist, one word only — and the client is sent the list. The answer is **every
name of the list in the order given, joined by commas**, the separator a `select_multiple` is stored with (ADR-287 §5.10,
*comma-separated, as Survey123 stores them*), so `selected()`, `selected-at()`, `count-selected()` and
`jr:choice-name()` read it unchanged, and Data, the Inbox, links and reports split it where they split a
`select_multiple`. It makes a text field of 255, or of the whole list joined when that is longer; no coded-value domain,
for the same reason a `select_multiple` has none (ADR-287 decision item 11 (c)). Republishing over a layer whose field is
shorter than a grown list is refused in words, as a longer `bind::esri:fieldLength` is. Refused, each in words: a field
length shorter than the list joined; a field type other than text (`null` keeps it out of the layer); a literal default
that names a choice not in the list, or one twice; `or_other`; `search()`; a name with a comma or a space in a ranked
list; and two choices of one name in it, even with `allow_choice_duplicates`. `bind::type odk:rank`, pyxform's, is the
type it already has and changes nothing. A `choice_filter` is accepted.

**The fill page.** A rank is a fieldset of its label and an ordered list: each row its place, its picture and recording
when the choice has them, its label in the form's language, and **Move up** and **Move down**, real buttons of 44 px,
named by the choice's label. After a move the focus stays on the moved choice's same button, or on its other one where
it has reached an end, and a polite live region says *{label}, position {n} of {m}.* A handle drags a row with a mouse,
a pen or a finger. Unanswered, the places are drawn muted and **Keep this order** is offered; answered, **Clear the
order** takes it back to unanswered. Required, constraint, relevant and read-only work as on any question; read-only, in
`mode=view` among them (§5.11), the order is drawn with no buttons and no handle. A default is an order: the names it
gives come first, the rest after them in the list's order. A value read back from the layer (Inbox, `mode=edit`) and a
draft keep the string as it is. A link's `field:` gives the names in order, the rest following. The list is CSS logical
properties only, so it is mirrored in Arabic.

**The designer.** Add's Choice shelf has **Ranking**, which writes `rank` over a new two-choice list whose choices are
edited as a select's are; its type switch is among Single choice, Multiple choice, Dropdown and Likert, which the family
switch already allowed. Its card numbers the first five choices. A condition on it is a multiple choice's (*includes*).

**Studio.** Data shows a ranking's labels in its order. Analyze draws a ranking's card (§5.12) as Survey123 scores
one, the first place highest: a choice gets *m* points for each first place among *m* choices and one for each last,
and the scores are drawn as bars, the highest first; the table beside them gives each choice's score and its average
place. Data's filter offers *is ranked first*.

**INFERRED (z).** An untouched ranking is unanswered, as Survey123's page says — but the person who agrees with the
order shown has a **Keep this order** button to answer with it, where Survey123's web designer page has them rank every
choice. Without it, agreeing would mean moving a choice away and back.

**INFERRED (aa).** The whole list is ranked, every choice drawn in place, rather than Survey123's web form's *select the
choices in any order, then drag*. The stored answer is the same, the full list in order; drawing it at once is one
control for a keyboard and a screen reader instead of two.

**INFERRED (ab).** A choice filter that offers other choices changes an answer already given: the names no longer
offered leave it, the newly offered ones join at the end, as a select drops a choice its filter no longer offers.

**INFERRED (ac).** Survey123's Analyze scores a ranking with the first choice highest (its *Analyze* page); the exact
points were not seen, so *m* for first down to 1 for last is ours, with the average place beside it. The filter's *is
ranked first* is ours too. Every answer holds every choice, so *includes* would match them all; which came first is what
tells answers apart.

**INFERRED (ad).** A comma or a space in a ranked list's names is refused, not warned: Survey123's page says *avoid*,
and the client splits an answer on both, so such a name would come back as two.

**Not done.** Survey123's random first order of the choices; a report-template keyword of its own for a ranking (it is
read as a `select_multiple`'s: `countSelected`, `selectedAt`, bullets). The MCP and the in-app assistant still create
the types they listed, without `rank`.

**Checked by** `AFormTakesARankQuestionTests` (13: accepted and off the refused list; a missing list, a second word,
`or_other` and `search()` refused; the field's type and length; a default; a choice filter; duplicate and comma names;
what the client is sent; the workbook round trip) and the report test's ranking (labels in order, `countSelected`,
`selectedAt`, bullets), and on the fixture by `forms_rank_check.py` in English, Turkish and Arabic: the order, the
moves and their focus, the ends, the words, a mouse drag, Keep this order, what is stored, view, Data, Analyze's scores
and a phone's targets.

**Reviews.** Drawn in a browser before its review, a move by a button changed the answer and left the rows where they
were: the order the widget compared with had been set before the rows were moved, so nothing seemed to need moving.
The forty-fifth review then returned *rework* with a critical: a drag moved a row one place and stopped, unsaved, and
left the widget redrawing nothing — moving the row moved its handle and dropped the pointer's capture, so the release
was never heard. The document now follows a drag, by its pointer, and a drag always ends. Its major: an unanswered
ranking, numbered 1 to 4, looked answered, and Submit sent nothing; it now says *Not answered yet. Move a choice, or
press Keep this order.*, to the eye and in the list's description. Its minors: at an end the pressed button kept the
focus no longer — the next Enter took the choice back — and now keeps it, marked unavailable; every row's buttons were
*Move up* and *Move down*, and are now named with their choice; and Data shows a ranking with its places, *1 Fruit · 2
Wood*. **Not changed:** the fill page's own words are Turkish or English (`fill.js`'s table), so Keep this order is
English in Arabic as the page's two hundred other words are. A table for the ranking's six alone would make a
half-translated page; the page as a whole is the debt.

### 5.16 Address *(2026-12-18)*

Survey123's web designer has an Address question, and ADR-287 §5.10 refused the `geocode` appearance behind it
(*geocoding a text answer is not in the first version*). Survey123's public pages, read that day:

- The web designer's *Location* page (`doc.esri.com/en/arcgis-survey123/latest/create/web-designer/location.html`):
  *"The address question type provides a text box for entering an address."* *"Begin typing an address, and a series
  of autocomplete options will appear suggesting locations"*; without a locator set on the question *"the question will
  use your organization's chosen locator"*. It can submit the address as text, or *"both the selected address as text
  and its location as a point geometry"* — but *"If a map or location list question is present in the survey, you can
  only submit the address as text."* In XLSForm *"this question type is a text question with a geocode appearance."*
- The appearance page (`…/create/main/xlsformsappearance.html`): `geocode`, on `text`, *"Search for and submit a
  geocoded address"*, in the web app and the field app.

Neither page says how a question names its locator, what happens offline, or how a calculation reads the chosen
candidate. Esri's community post *Survey123 Tricks of the Trade: Addresses, and the XLSForm geocode appearance* answered
404 that day and was not read; `geocode=<locator item id>` in `bind::esri:parameters`, and the need for a connection,
are taken from the brief that named it, and are INFERRED (ae).

**The server.** `geocode` is off `RefusedAppearances` and on `SupportedAppearances` for `text` alone; on any other type it
is refused with the type it applies to. `bind::esri:parameters` takes `geocode=<id>` on such a question: 32 hexadecimal
characters, a locator's item id (ADR-326), lower-cased; anything else, or `geocode=` on a question without the
appearance, is refused in words, and so is a key other than `geocode` and `calculationMode` there. `geocode` with
`multiline`, or with `body::esri:inputMask`, is refused: one line of answer, the address found, which a mask would
change. The question is stored as any text is. **Where the locator is** is worked out per request, for the person asking
(`FormEndpoints.GeocodersAsync`): the named locator when they may use it, otherwise none; without a name, the first
entry of the portal's locator order they may use — the one `portals/self` gives them first in
`helperServices.geocode` (ADR-326 §5.7), which is how Survey123's *organization's chosen locator* is read here. The form
client's JSON carries it on the question as `geocoder`, an address on this server's own path (its path base and the
service's path), and so does the designer's preview. At upload, at check and at every publish a named locator the
publisher may not use, or that is not a locator, is refused at the row, answered as not there whether it is missing or
unshared, as a layer a form queries is (ADR-287 §5.23). With no locator the publisher may use, the form is accepted and
the check's notices say the question is filled in as plain text.

**The fill page.** An address question is a WAI-ARIA 1.2 combobox: an input with `role=combobox`, `aria-expanded`,
`aria-controls` naming a listbox, `aria-activedescendant` on the option the arrows reach; Enter chooses, Escape closes.
From the third character, 250 ms after the last key, it asks the locator's `suggest` (six at most) and lists the
answers; a locator whose `suggest` is refused is asked `findAddressCandidates` with `SingleLine` from then on. Choosing a
suggestion resolves it by its `magicKey` through `findAddressCandidates` and stores the candidate's address; whatever is
typed is the answer until then, and stays the answer if nothing is chosen, as Survey123 keeps typed text. A polite live
region says how many were found, that none match, or that the search did not answer — each time adding that what was
typed is kept. With no locator for this person, or offline, the box is a plain text box with a line under it saying
why. Read-only, `mode=view` among them (§5.11), it is the text alone. The list is the type-ahead box's own (§5.19), its
options 44 px, CSS logical properties only. Requests go only to the page's own origin, with the member's own sign-in.

**The designer.** Add's Location and media shelf has **Address**, writing `text` with the `geocode` appearance, known
back from a workbook by that appearance; its type switch is the text family's, and leaving Address takes its `geocode=`
away. Its Edit panel has a **Locator** choice: *The organization's default*, or a locator from `/content/locators`, which
writes `geocode=<id>` into `bind::esri:parameters`; a locator the workbook names that is not among the author's is kept
by its id.

**INFERRED (ae).** `geocode=<item id>` in `bind::esri:parameters` names the locator, and the search needs a connection,
from the brief and the unread community post, not from a page read. A locator's address in that cell is refused: this
server's locators are items, and an id is what an item is known by.

**INFERRED (af).** A named locator the person filling in the form may not use gives no locator, not the default: the
author chose that one, and another locator's addresses in its place would be answers nobody chose. The question is then
a text box, which is what it is offline too.

**INFERRED (ag).** Survey123 can submit the address's point as the record's location. Here, choosing an address sets the
record's first geopoint, in its own table, when that geopoint is empty, not calculated and not read-only, and the live
region says so. A later address moves a point an earlier address put there, and says so; a point the person placed or
typed is theirs and is never overwritten (review 46). A Location list's location is calculated, so it is never set from an address,
which matches Survey123's *only submit the address as text* beside a location list. There is no setting for it, and
geotraces and geoshapes are not touched.

**INFERRED (ah).** The answer is the address of the candidate the suggestion resolves to, not the suggestion's text,
where the two differ; a failed resolve keeps the suggestion's text.

**Not done.** Reading the chosen candidate's other properties in a calculation (Survey123's community post describes
it; not read, not built); the designer's choice between *address as text* and *address and point* (here the point is
set only into an empty geopoint, (ag)); a search extent or a country on the request; the MCP and the in-app assistant's
types; a display form of the address from a point locator, which answers its normalised match (review 46 (4)).

**Checked by** `AFormTakesAnAddressQuestionTests` (accepted on text and off the refused list; refused on four other
types; `geocode=` read, refused when not an id, off an address question, or beside another key; `multiline` and an
input mask refused; what the client is sent for a default, a named, an unusable and a plain question; the default from
the portal's order under a path base, and the notice when there is none; the workbook round trip). On the fixture, `forms_address_check.py` checked it in English, Turkish and Arabic against a locator made from a
form's own points: suggestions from the third letter, the arrows and Enter, the address and its point stored, an
unknown address kept and said, and the designer's Address card. **Seen on the way:** a point locator (ADR-326) answers
its normalised match — *12 oak st* for *12 Oak Street* — so that is what an Address question stores from it. That is
the locator's, and is left to it.

### 5.17 Location list *(2026-12-18)*

The same *Location* page: *"The location list question type allows users to choose a location from a drop-down list."*
*"The choice is submitted as text, and its corresponding geometry is submitted as the location for the survey
response."* The source is a feature layer of *"point, line, or polygon (area) features"*; *"Specify the labels to display
in the list"*; *"You can filter the list by location, value, or both."* In XLSForm it is *"a select_one question with
autocomplete and search appearances"* with *"a hidden geopoint, geotrace, or geoshape question with a calculation."*

Both halves are built already: `search()` over a layer and `pulldata("@layer")` (ADR-287 §5.23). So a Location list is
the designer's: two rows it writes, and reads back as one question.

**What it writes.** `select_one <list>` with the appearance `autocomplete search("<list>?url=<layer>&orderByFields=<field>")`
over a list of one row naming the field (its `name` and `label`, §5.23); and right after it the layer's location type —
`geopoint`, `geotrace` or `geoshape`, from the layer's `geometryType` — named `<question>_location`, with the `hidden`
appearance and the calculation `pulldata("@layer", "getValue", "geometry", "<layer>", concat("<field> = '", ${<question>}, "'"))`
(without the quotes for a whole-number field). The layer address is this server's path, `/rest/services/…/FeatureServer/<n>`.
The evaluator's `getValue` takes the property, the address and a where clause (`LAYER_OPERATIONS`, 4 to 5 arguments);
`getValueAt` would need a location the person has not given.

**The designer.** **Location list** on the Location and media shelf asks, in the tools' place, for the layer — typed, or
chosen from the layers `/admin/layers` lists to an author who may list them — reads it (`?f=json`), and offers its text
and whole-number fields; Add writes the pair where Add puts a question. A table that already has a location question is
told so and offered none, since a table has one location (ADR-287 §5.2). The pair is one card: moved, deleted and undone
together (its tree node spans both rows), not duplicated, its problems shown on it, its panel saying which field of
which layer it lists; a new name for the question is written into the location's calculation. It is known back from a
workbook by the pair's shape: a `select_one` searching a layer, followed by a hidden location question whose calculation
reads `getValue("geometry")` from the same address by one field.

**The fill page.** `search()`'s type-ahead box lists the field's values from the layer, and the hidden question's
calculation queries the chosen feature's geometry. A point went into a geopoint already; a line into a geotrace and an
area into a geoshape went in as JSON text, which is not a geotrace's or a geoshape's answer. Fixed: they go in as the
vertices a record read back from the layer is drawn with, its first path or ring.

**The server.** Nothing new: the check already reads both rows, and both addresses are checked at upload and publish as
§5.23's are.

**INFERRED (ai).** The list is every feature's value of the field, in that field's order, narrowed as the person types;
Survey123's location and value filters are not offered by the designer (a workbook may still write them, §5.23). The
choice stored is the value, and its label is the same field.

**INFERRED (aj).** The where clause matches the chosen value with `=`; two features with one value give the first's
shape, and a value holding an apostrophe finds nothing, as the quote is not doubled (XLSForm has no replace function).

**INFERRED (ak).** Changing a Location list's layer or field is deleting it and adding another; the panel says so. A
multipoint layer is refused, as `getValue("geometry")` gives no geopoint for one.

**Not done.** Survey123's location and value filters in the designer; a label field different from the stored one; a
layer of another server (refused by §5.23 (a)).

**Reviews.** UX review 46 (round 1, both §5.16 and §5.17, en/tr/ar, 1440 and 390, light and dark, offline):
rework, nothing critical. Fixed: (1) *major*, a second address left the first one's point on the record — the point an
address set now follows the next address chosen, (ag); (2) *major*, Enter in the box sent the whole form while the phone
labelled the key *Search* — Enter now searches where the box can, and the key says *next* where it cannot; (3) *major*,
in Arabic a Latin address in the list read *oak st 12* — each option and the box take their direction from their own
text, in the type-ahead as well; (5) the choice is said in one sentence a translator can order; (6) a Location list's
layer address is read as it is typed or pasted, not only when the box is left; (7) its layer is named by its title in
the panel, the path under it wrapping; (8) the default locator is named in its option, and the Address panel says it
also fills the table's location question while that is empty. **Disagreed:** (4), that the answer should be a display
address rather than the locator's normalised match: that is the point locator's output (ADR-326), not this question's,
and is left to it under *Not done* in §5.16. Gates on the reviewer's snapshots: axe 0, target size, states (light and
dark) and overflow all OK. **Round 2** (review 47): 1, 6, 7 and 8 fixed; 2, 3 and 5 only partly — offline, Enter
still sent the form; the Location list's box kept the page's direction; *{0} chosen* was in no locale — all three now
done: Enter never sends from the address box, the type-ahead's box takes its text's direction, the chosen words are
isolated in the sentence and the sentences, the choice count among them, are in the five locales. The default
locator's name is repeated under its select, which a narrow screen cuts. (4) was accepted as the locator's. **Not
done:** (7)'s remainder, naming the layer by its service item's title rather than the layer's name.

**Checked by** `AFormTakesAnAddressQuestionTests` (the pair as the designer writes it accepted for a point, a line and an
area, both rows querying the layer, the hidden row the table's location). The designer's pair recognition was checked
against the calculation it writes, in Node; and on the fixture `forms_address_check.py` chose a place by typing, stored
its value and its point as the record's location, and saw the pair as one card in the designer. Since review 46 it also
checks that Enter in the address box does not send the form, that every option keeps its own direction, and that a
second address moves the point the first one set and says so.

### 5.18 A repeat's rows on Data, under the row they belong to *(2026-12-18)*

Survey123's Data tab shows a repeat's records in their own table, related to the survey's, and selecting a survey
record narrows the related table to its records. Data had the tables (§5.10) but a repeat row said nothing about whose it
was, and its table could not be narrowed: §5.10 left both undone.

- **The row it belongs to.** A repeat's table starts with a column naming its parent. For a repeat of the submissions it
  is *Submission*: the parent's first answer (its number where it has none), a button named with that answer and its
  sent time that opens that submission in the record panel, as a top row's does. A repeat row's own *Sent* — its
  submission's time — comes after its answers and is left out on a phone, where the answers need the width.
  For a repeat inside another repeat it is that repeat's label and the parent row's number. The parents are read with
  one query per hundred rows on the page, `globalid in (…)` on the parent's layer, so it costs a request a page and not a
  request a row. A parent that is not found is said as such in the cell.
- **Only the open submission's rows.** Above a repeat of the submissions, a switch narrows the table to
  `parentglobalid = '<the open submission's globalid>'`. It follows the open submission: opening another, from the map
  or from the column, redraws the table with that one's rows, and closing it turns the switch off, shows every row and
  says so. With no submission open the switch is off and marked unavailable (`aria-disabled`, so it stays in the tab
  order with its hint), and a hint says how to open one.

**INFERRED (al).** The narrowing is offered on a repeat of the submissions only. A repeat inside a repeat would need the
open submission's rows of every repeat in between, which is a query per level; its parent column is what shows the way
up instead.

**INFERRED (am).** The switch is the reader's choice and stays while a submission is open, across tabs and from one
submission to the next; closing the submission ends it, and it is not in the link. Survey123 narrows on selection with no switch, but there the related table sits beside the main one, and here
a repeat's table is a tab in the main one's place, where a table that silently changed with each submission opened from
the map would read as rows going missing.

**Not done.** Repeat rows are not opened in the record panel (Survey123 shows a related record there); a submission's
panel does not list its repeat rows; the submissions' filter still does not reach a repeat's table (§5.10).

**Reviews.** UX review 47 (en/tr/ar, 1280 and 390, light and dark): rework, nothing critical. Fixed: (A1) *major*, the
column named every submission by its sent time, the same for two sent in one minute — now by its first answer, the time
in its name; (A2) *major*, closing the panel showed the switch off while it was still on, and the next submission
narrowed the table unannounced — closing now turns it off and says *Showing every row*; (A3) *major*, on a phone the
answers were off-screen behind two columns of the same time — answers first, Sent after them and gone below 600 px;
(A4) the unavailable switch used `disabled`, out of the tab order with its hint — now `aria-disabled`, muted; (A6) the
count said was the page's, now the table's. **Kept:** (A5), a checkbox announced as a switch, is Form view's pattern
too and is the product's to change, not this screen's. Gates: axe 0, target size, overflow, states OK; a dark-states
failure on Home's *All groups* link carried in the snapshot is not this screen's.

**Checked by** `forms_repeat_rows_check.py` on the fixture, in English and Arabic: a form with a repeat and two
submissions of two and one rows, each row named by its submission's first answer, the answers before Sent, the button
opening the right submission, Print (§5.19), the switch narrowing to two rows and keeping the focus, following the next
submission opened to its one row, and turning off with every row shown and said when the panel closes.

### 5.19 Print in the record panel *(2026-12-18)*

Survey123's record panel on its Data tab prints the submission it shows. Data's record panel (§5.10, §5.11) now has
**Print** beside Edit and Delete, for everyone who can open the panel, not only those who may change the record: it is
the browser's print of the panel alone — the form's title, who sent it and when, and every answer under its label —
without the app, the table, the map or the panel's own buttons, the way Analyze's *Print current view* prints its cards
(§5.12).

**INFERRED (an).** It prints what the panel shows, which is the submission's own table: a repeat's rows are not in the
panel (§5.18 *Not done*) and so are not printed. A printed record with its repeats, its photos and a layout of its own
is Reports' (§5.10), as Survey123 keeps its feature reports apart from Print.

**Checked by** `forms_repeat_rows_check.py`, which opens a submission, presses Print with the print media emulated and
measures that the panel is the only thing on the page and its buttons are gone.

### 5.20 The page's default look *(2026-12-18)*

Set beside Survey123's at 1440 and 390 pixels, the fill page was the step furthest from it: a plain white bar, every
question in a card of its own on a grey page, Submit at the end of the row, *Download for offline use* as the first
thing above the questions, and a date and time in one browser box. A Survey123 survey opens as one sheet — the title
in a coloured band, the questions as the rows of one card under it, Submit centred at the end — whatever its author
chose, because a theme is always set.

The page now has that shape by default. `fill.js` puts `.sheet` on the page and `fill.css` draws the title in a band
over one card on a tinted page, the questions as rows without borders of their own (an answer in error still shows its
red edge), the description divided from the questions by a rule, and Submit centred and at least ten characters wide
when there is no Back. A form's own header colours (§5.1) fill the band; a page colour it sets is the page around the
card, as before. Below 720 pixels the band and card take the screen's width, as the column did.

A dateTime question is a date box and a time box side by side, one answer stored as before: a link's `field:` value,
a draft reopened and a record opened to change fill both boxes, and *required* is said as it was.

**INFERRED (ap).** Without header colours of its own, the band is Graticula's pair — `#1a4f8f` under white, 8.2:1, and
`#23406b` under `#f2f5fa` in the dark, 9.5:1 — not Survey123's default theme, whose colours are Esri's.

**INFERRED (aq).** The sheet is the look of a page of its own and of the designer's preview. `hide=theme` keeps the
plain page, as it already took the author's colours away (§5.3), and so does a frame on another page of this server —
an experience's Survey123 widget (ADR-361 §5.34) — which draws its own chrome around the form.

**INFERRED (ar).** A date typed alone is kept at midnight on the device's calendar until a time is typed, as a date
question's answer is; a time typed alone waits in its box for a date and is not stored, since a time without a day is
no moment. Each box is named by the question's label and its own visible *Date* or *Time*, where Survey123 uses
placeholder text, because a placeholder is gone once the box is filled.

**INFERRED (as).** *Download for offline use* is at the foot of the page, under the card, centred. The page opened from
the device with the server out of reach says so above the questions as well as beside the button
(*Opened from this device; the server could not be reached.*), since that sentence is the reason to read on.

**Checked by** `fill6_shots.py`: the page is a sheet, the band takes Graticula's colour, Submit is centred, the offline
panel is after the form, the two boxes are named, a date and a time make one stored answer, a reopened draft fills both,
*required* is still said, and a time typed first survives its date. It also takes the page light and dark at both
widths, with a themed form and with `hide=theme`.

### 5.21 The band, Analyze's questions, the period and the gallery *(2026-12-18)*

The owner asked whether Forms now looks like Survey123 (*"Survey123 e benziyor mu"*). Measured side by side at
1440×900, screen by screen, against the QA portal's Survey123: the structure was the same and the look was not. Six
differences were named, and the owner said *"yap"* to closing them. This section is five of them; the sixth, the page
people fill in, is §5.20.

- **The band.** Survey123's website keeps a survey's name and its tabs in one coloured band across the top of every
  page of the survey, the tab shown ringed. A form's item page now does the same (`#docPagehead.formband`): its title,
  the six tabs and the page's actions in one row on a band of Studio's own dark blue, white on it at 11.4:1 light and
  12.0:1 dark, the resting tabs 8.2:1 and 8.6:1. The picture and the *Form · size · owner* line leave the band;
  Overview's Item information says both. The designer's bar is the same band, the form's tabs in it with Design
  ringed, and Undo, Redo, Preview, Save and Publish on its right where Survey123 keeps them. *Back to the form's page* is the Overview tab now.
- **Every tab as wide as Data.** Survey123's pages are the window's width. Data already was, to 1720 px; Overview,
  Analyze, Collaborate and Settings now are, so the band keeps one width as the tabs change.
- **Analyze's questions.** Survey123's Analyze opens with its Navigation beside the cards. The question list here was
  behind its button; it is open by default where the window is at least 1,100 px wide, and has a box that filters it by
  the questions' words. A card's head is in the accent's tint. A date histogram leaves its empty periods unlabelled: a
  row of zeros was most of what the chart said.
- **The period.** Survey123's Data and Analyze have a date range — two dates. Overview's and Analyze's *Sent in* had
  presets only; both now have *Between dates…*, which shows a start, an end and Apply. Data's toolbar has the same
  control, and the dates that were inside its Filter box moved to it: one place for them, where Survey123 puts them. An
  end before its start is refused there with a sentence, as the Filter box refused it.
- **The gallery.** Survey123's gallery is four large tiles a row. The Forms gallery is as wide as Data, its tiles at
  least 360 px — three a row at 1440, four from about 1,580 — and a tile without a picture of its own keeps a 2:1 area
  up to 180 px tall with its glyph large on the accent's tint, so the rows stay even. A phone keeps the 72 px band,
  where a picture's area would be one card per screen.

**Reviews 49 and 50.** UX review 49 (this section) rejected the first round: the band's tab menu on a phone was white
on white, the item pages' More sheet opened below a phone's screen (an older fault the band made visible), the tabs
were read after the actions they are drawn before, and the designer's tabs scrolled sideways on a phone. All nine
findings were repaired and its second round accepted with two minors, both repaired: Data's status names the period,
and a tile without a picture is shorter. UX review 50 (§5.20) accepted with minors in two rounds: a time without its
date says so, a form opened from the device says it once and does not offer to download itself, the picker's focus
stop is ringed, a long title is smaller on a narrow phone. Offline fonts are D-651.

**INFERRED (at).** The band is Studio's colour, not the form's theme. The theme is the page people fill in (§5.2,
§5.20), and an owner who chose a pale header would otherwise get a pale band behind white words on every page of the
form; Survey123's band is likewise its app's colour, not the survey's.

**INFERRED (au).** Every tab of a form's page is wide, not only Data and Analyze. Two widths for one band moved its
edges by 270 px between Overview and Analyze at 1440.

**INFERRED (av).** Analyze's question list is open by default only at 1,100 px or wider; below that it would put the
cards under the list, and it stays behind Navigation. The reader's own choice is kept while the page is open.

**INFERRED (aw).** Data's presets write their start date into the dates, not a preset: the table, the map, Analyze,
the export and the report all read the same two dates, so a preset is a way of filling them and nothing reads
*Last 30 days* as a rule of its own. The select shows the preset again only while the dates still are that preset's.

**INFERRED (ax).** Filter's Clear clears the question's filter and keeps the dates, because the dates are not in the
Filter box any more. *All time* clears the dates.

**INFERRED (ay).** Three tiles a row at 1440, not Survey123's four. A tile here carries five labelled ways in
(Overview, Design, Analyze, Data, Collaborate) where Survey123's carries icons; at four a row they wrapped to a second
line and the tile grew taller than three a row made it (UX review 49, 6).

### 5.22 The gallery's band, Overview's rings, Analyze's place and the designer's canvas *(2026-12-19)*

The owner asked again whether the screens now match Survey123's (*"ekran görüntüleri orjinal survey123 ile tutarlı mı
şimdi"*). Measured again at 1440×900: the structure was the same and most of the look was too. Four differences were
left, and the owner said *"hepsini yap, halkaları da al"*: close them all, and take Survey123's rings as well.

- **The gallery's band.** Survey123's *My Surveys* page opens with a coloured band holding its title, *New survey* and
  the search. The Forms gallery's head is now the same band as a form's pages (§5.21): the title and its sentence, New
  form, and the search on its far side. The search moved from the bar under it to the head in every app's gallery, so
  Dashboards and Experiences have it in the same place; only Forms' head is a band.
- **Overview's rings.** Survey123's Overview shows its four counts as large rings, each in a colour of its own with its
  label under it. Overview's four tiles are now rings: Total records, Participants, First submission and Last
  submission, a date as its day and month over its year with its time under them. The four colours only tell the rings
  apart and are each at least 5.4:1 on the light surface and 8.6:1 on the dark one; in forced colours the rings take the
  system's text colour. The period moved to the far side of the *Submissions* head, where Survey123's Overview keeps
  its date range.
- **Analyze's place.** A form's first location question is the layer's geometry, not a column, so Analyze left it out
  of its list and cards. Survey123's Analyze lists it. It is now listed in the form's order, and its card counts the
  records that have a place: the layer's count of features intersecting the whole world's envelope, since a record
  without a place has no geometry. The card says the places are on Data's map and has *Show on Data's map*, which opens
  Data with its map shown and puts the focus on the map. Data's filter still does not offer it: a filter is a where
  clause on columns.
- **Data's map and the designer's canvas.** Data's map runs to its panel's edges, as Survey123's runs across its page;
  beside an open record it keeps its end edge. The designer's canvas draws the form as the fill page will (§5.20), as
  Survey123's designer draws its survey: without colours of its own, the fill page's band behind the title and its tint
  around the sheet.

**Review 51.** UX review 51 rejected the first round. *Show on Data's map* opened Data's map on open sea: the map had
been made while Data's panel was hidden, 0 px wide, and fitted to nothing. It now waits until it first has a width,
then sizes itself and fits the points, which also repairs a plain move from Analyze to Data. The button scrolls the map
clear of the page's header before focusing it. The other findings were minor: the button looked like a label and is now
an outlined button with a map icon; the card's sentence was rewritten; a ring's time is 13 px; and the gallery's band
has a border, so it keeps its edge in forced colours. Separately, the layout check found that the designer's band ran
Save and Publish 42 px past a 390 px screen while a change was unsaved, a fault from §5.21; the band's actions now wrap
on a phone. The second round accepted with minors, two faults older than this section, both repaired: on a phone the
tab menu stayed open over the page after a tab was chosen from it, because the tabs are redrawn before the page's
closer looks for the chosen link; and a tab chosen with the pointer left the focus on the page. The menu now closes
before the redraw and the focus returns to its button, or stays on the chosen tab.

**INFERRED (az).** The rings' numbers are in the ring's colour, as Survey123's are, though the data-visualisation rule
here is that text wears the text colours. They encode nothing (the colour says which ring, not how much), each passes
4.5:1, and the label under each is in the page's muted ink.

**INFERRED (ba).** A ring keeps the time under the date. Survey123's rings show the date alone; review 31 asked for the
time, and the ring has room for a third, smaller line.

**INFERRED (bb).** Only Forms' gallery is a band. Dashboards' and Experiences' galleries follow ArcGIS Dashboards' and
Experience Builder's, which have no band; the search moved in all three so the galleries stay one layout.

**INFERRED (bc).** Only the first location question is listed in Analyze, the one that is the geometry. A second
location question is a column and was already listed, with the same card.

### 5.23 An administrator's second list is the organization's *(2026-12-19)*

The owner, looking at the comparison: *"organization durumu shared with me'ye göre daha mantıklı olabiliyor. Adminler
için. Değişiklik yapmak gerekirse diye"*: for administrators, Organization is the better list, so they can find a form
that has to be changed.

The gallery's second list was always *everything not mine* (`/content/documents` filtered by `mine`). The server already
gives an administrator every item, because `admin:viewAllContent` reads everything (`LayerAccess.Evaluate`). For an
administrator, that list was therefore the whole organization, and *Shared with me* was the wrong name for it. Nothing
was missing on the server. The name was wrong, and the address with it.

- A reader who holds `admin:viewAllContent` sees **My organization** in that place, as Survey123's and ArcGIS
  Dashboards' galleries name it, at `/studio/forms/organization`.
  The same applies to `/studio/dashboards/organization` and `/studio/experiences/organization`. When the list is
  empty, it says *Nobody else in the organization has a form.*
- Every other reader keeps **Shared with me** at `…/shared`, because what was shared with them is all that list holds.
- Either address reaches the reader's own list. The address is replaced in the history, so a link copied by one
  kind of reader still opens for the other.
- What a card offers is unchanged. Design, Collaborate, Settings and Delete were already drawn by the item's
  `manages`, and an administrator with `admin:manageAllContent` holds it for every item.

**INFERRED (bd).** The administrator's *My organization* replaces *Shared with me*; it is not a fourth tab beside it.
Every item shared with an administrator is also in the organization's list, so a second tab would list a subset of
the first.

**INFERRED (be).** The list follows `admin:viewAllContent`, the privilege that makes it the organization's, not
`admin:manageAllContent`, which decides only what a card offers. A role that may view all content and change none of
it sees *My organization* and cards with no Design.

**INFERRED (bf).** Dashboards and Experience Builder follow Forms, because the three galleries are one layout. ArcGIS
Dashboards' and Experience Builder's own galleries also have an organization list.

**Review 52** (ux-designer, from the code) accepted this with changes, and both changes were made:
- The label was *Organization*. Studio's Content page already has a scope called *Organization*, and it lists only
  items shared with the organization, never anyone's private ones. One word would then name two different lists, so
  the gallery says *My organization*, as its reference does.
- An unknown scope was written into the address as `/forms/mine`, although the link marked current is `/forms`. It
  is now written as `/forms`.
- The review also noted that an administrator no longer has a list of only what was shared with them. Survey123
  shows both lists. That is kept as an open point, not built.

### 5.24 A viewer only views, and fills in only forms shared with everyone *(2026-12-19)*

The owner, 2026-12-19, after it was measured that an account of the Viewer user type, and one of the Viewer role, sent
answers to a form shared with the organization and to one shared with everyone:

> *"viewer kendi yaptıklarını düzeltebilmeli mi emin değilim. normalde viewer'in tek yapabilmesi gereken view etmek.
> ama public bir survey'e de insert yapabilmeli."* … *"özetle viewer olan birisi … bizdeki forms sayfasını …
> açamamalı bile"* … *"o sayfa ona kapalı olmalı"*

A viewer only views. The one exception is a form shared with everyone, which anybody fills in, signed in or not, so
a viewer may fill it in too. Forms itself is closed to them. Esri's rule differs: a signed-in Viewer cannot submit
even to a public survey. The owner called that absurd, and this rule departs from it on purpose.

What was there before: an add-only view (ADR-287 §5.11 (l)) took rows from anybody who could read it, and a form's
Inbox (ADR-300 §5.1) took updates from any signed-in member it showed rows to. Neither asked for a privilege, so a
viewer could do both.

- **Who is a viewer** (`Authorize.IsViewer`): an account that holds neither `features:edit` nor `content:create`. That
  is the Viewer role, whatever the user type, and the Viewer user type, whatever the role.
- **The server.**
  - An add-only view takes rows from anybody who can read it when the view is shared with everyone. Otherwise it
    takes rows from anybody who can read it and is not a viewer.
  - A per-reader view refuses a viewer's updates.
  - A viewer's request for `form.json` of a form not shared with everyone is refused with 403. The refusal gives the
    reason, so a viewer never fills in a form only to be refused at Submit.
  - A form shared with everyone gives a viewer no Inbox.
  - The owner of the form and an administrator are unaffected.
- **Studio.**
  - The Forms gallery tells a viewer that it is not open to them and lists nothing.
  - The app launcher does not offer Forms to a viewer.
  - A form's item page shows a viewer an item's Overview, without Forms' tabs or results.
- **The Viewer descriptions.** The role and the user type now both say that a viewer fills in forms shared with
  everyone.

**INFERRED (bg).** A viewer is the Viewer role or the Viewer user type: whoever neither edits features nor creates
content. The User role creates content and edits no layer. It is not a viewer, and it keeps filling in forms shared
with it, as it did.

**INFERRED (bh).** A viewer does not open a form that is not shared with everyone; refusing only its Submit is not
enough. *"Açamamalı bile"* was said of the Forms page. It is applied to the form as well, because a form that opens
and cannot be sent is the trap the 403 exists to prevent.

**INFERRED (bi).** A viewer has no Inbox and changes none of their own answers. The owner was unsure, then said a
viewer should only view.

**INFERRED (bj).** A viewer's page for a form shows the item and none of Forms' tabs (Analyze, Data). Those tabs are
Forms' pages, and *"o sayfa ona kapalı olmalı"* closes Forms to them. The layer itself, if it is shared with them,
can still be read in Map Viewer, because that is viewing.

**INFERRED (bk).** The rule is about add-only views, not only forms'. Every add-only view refuses a viewer unless it is
shared with everyone, because the reason, *a viewer only views*, does not depend on who made the view.

**Reviews.** The fifty-third review (ux-designer, 2026-12-20) returned *rework*. Two of its findings were critical: the
fill page's refusal came out garbled in Turkish and Arabic, and the item page of a form shared with the organization
still offered a viewer *Open form*. Its major finding was that the launcher kept offering Forms after an in-place
sign-in. Each is repaired:
- The 403 carries `reason: "viewOnly"`, and the page says the refusal as one whole sentence in the reader's language,
  under its own heading, with a way back to Studio and no empty Outbox.
- *Open form* is drawn for a viewer only on a form shared with everyone.
- The launcher asks who is signed in each time it opens, and hides Forms rather than removing it.

The minor findings are taken too:
- The gallery no longer promises a link it does not show.
- A reader is told *No summary.*, *No description.* or *No metadata.* rather than asked to write one.
- The Arabic agreement is corrected.

The fifty-fourth review confirmed six of the seven and found the refusal's heading still English. The heading carries
the form's own title, kept from translation; on a refusal it carries the page's words, so it is now released to the
translation. The other refusals ("The form could not be opened") now take the same heading, hidden Outbox and focus.

### 5.25 The rest of Survey123's link parameters *(2026-12-20)*

Step 2 left five of Survey123's link parameters unread (§8). The fill page now reads them, so a link written for
Survey123's web app either works here or says in the notices panel what it could not use, as every other parameter
does (ADR-287 §5.10):

- **`width`** sets the form's column, as Survey123's does: pixels from 280 to 4,000 (`900` or `900px`), or a share of
  the window above 0 and up to 1 (`0.5`). The header follows the column. A value outside those is a notice, and the
  page keeps its own 720 pixels.
- **`signIn=show`** offers **Sign in** beside the bar's tools to somebody who has not signed in. **`signIn=require`**
  asks them to sign in before the form, with the same link, and draws no form. Offline, `require` is not applied,
  because the device copy is what a person offline came for.
- **`open=web`** is this page and says nothing. **`open=native`** and **`open=menu`** hand Survey123's form to its
  field app; this page says it opens the form itself.
- **`version=latest`** says nothing, because the page always asks the server for the form first and uses the device
  copy only when it cannot. Any other value is a notice.
- **`encodeUrlParams=true`** packs the other parameters into one, **`code`**, and replaces the address with it; a
  link carrying `code` is read as the parameters it packs. `id` and `preview` stay as they are. A `code` that cannot
  be read is a notice.
- **`isOrgSignIn`** is read and ignored: this server has one sign-in.

**INFERRED (bl).** `code` is the parameters' query string in base64url. Survey123's own encoding is not documented
in a public source and was not observed, so a `code` written by Survey123 is not expected to open here. The packing
hides the parameters from a casual reader. It is not a secret, and the page refuses what it would refuse unpacked.

**INFERRED (bm).** `open=native` does not hand the form to Graticula Forms for Android (ADR-363). The app has no
address that opens a form yet, only its sign-in return. That address is the app's to add, and the parameter can
follow it.

**INFERRED (bn).** `signIn=require` asks only for a sign-in, not for a particular account. The form's sharing
decides who may open it, as before; `require` keeps an anonymous person from filling in a public form that the
publisher means for members.

**Reviews.** The fifty-sixth review (ux-designer, 2026-12-20) returned *rework*:
- *Sign in* was an unstyled link, 1.15:1 on the blue header. It is now drawn as the bar's other tools are.
- `width` moved the column but not the sheet's header. The header now follows it.
- A fraction now has a floor of 280 pixels, as pixel widths have.
- The `require` screen kept the placeholder heading and the empty Outbox. It now has its own translated heading, which
  takes focus, and hides the Outbox, as the refusals do.
- The notices came out in fragments when the language was chosen in Studio, and one Arabic line came out as a different
  sentence. That fault is older than §5.25: `scheme` and `autoReload` broke the same way. Each notice is now the
  parameter, kept from translation, beside its sentence, and the page's own sentences follow the language chosen in
  Studio before the browser's.
- Not taken: a return address on *Sign in*. Studio's sign-in has none to take.

### 5.26 A theme gallery, and a theme copied from another form *(2026-12-20)*

Survey123's Appearance panel starts with a row of theme tiles, and offers **Theme from existing survey**. The
designer's Appearance tab now starts the same way.

- **Theme** is a row of seven choices: *Default*, *Harbour*, *Forest*, *Sand*, *Slate*, *Berry* and *Sunrise*. Each
  writes the four colours below it at once (header, header text, button, page). *Default* empties them, so the page
  draws its own. The colours stay editable, and a colour typed by hand unchecks the theme it no longer matches.
- Every theme passes the checks the tab already states, measured when the themes were chosen: header text on header
  5.2:1 or more, white on the button 5.9:1 or more, links on the page 5.6:1 or more, and the footer's grey on the page
  5.6:1 or more.
- **Copy the colours of another form** lists the reader's other forms. It copies the four colours that form's
  published page draws, read from its `form.json`, into the boxes, to be saved with the rest.

Nothing new is stored. A theme is the four `graticula:` colour columns that §5.1 already keeps, so a workbook
written by the gallery is the same as one written by hand.

**INFERRED (bo).** The themes are this designer's own seven, not Survey123's. Survey123's default tiles are Esri's
colours and were not copied; the number and names are a choice made here.

**INFERRED (bp).** There is no organization's shared theme, the house tile of Survey123's gallery. It needs a place
for an organization's settings that a publisher reads. Copying from a form covers the same need in one step: a form
kept as the house theme.

**INFERRED (bq).** Copying takes the published colours, not the other form's saved draft. They are what people see,
and a form never published has none to copy, so the list offers published forms only.

**Reviews.** The fifty-eighth review (ux-designer, 2026-12-20) returned *rework*:
- *Copy colours* never copied: it read `appearance` from the top of `form.json`, where the page's form is under `form`.
  The test now copies from a published form.
- A stray arrow key in the group chose a theme and lost colours typed by hand. Colours that match no theme are now
  **Custom**, a tile that is checked then and brings them back when chosen again.
- Checked is shown by a tick as well as the border.
- The swatch's edge shows in the dark theme.
- The list offers only published forms, and the status line is announced again when it repeats.

The fifty-ninth review accepted it. Its one nit, Turkish names broken mid-word, is taken.

### 5.27 The thank-you links to the answer just sent *(2026-12-20)*

Survey123's thank-you screen has **Link** and **Use a survey link** buttons that put a link to the survey into the
message, so a respondent can view or edit the response they just sent, by its `globalId`. The designer now offers the
same as two buttons under *Thank-you message*:
- **Insert a link to view the answer** writes `{viewAnswer}` on a line of its own, at the caret.
- **Insert a link to edit the answer** writes `{editAnswer}` the same way.

On the fill page:
- `{viewAnswer}` and `{editAnswer}` become links named *Open your answer* and *Change your answer* in the reader's
  language. Each opens this page with `mode=view` or `mode=edit` and the GlobalID of the record just sent (§5.11).
- They are offered only to somebody signed in who can open the record: the form's owner or an administrator, who
  read every record, or a member whose Inbox holds their own (ADR-300). An add-only view gives no rows back to anybody
  else, so for them the link could only open to a refusal. The token and its line are left out, and the designer's
  hint says so. `form.json` says `manages` for this, true for the owner and an administrator.
- `{globalId}` written by hand in an address is replaced by the same GlobalID.
- The thank-you's addresses become links, as the description's do. One of this page opens in the same tab, and
  another site's opens in a new one. The thank-you keeps its lines, and a long address wraps.

What the link opens is decided where it always was (§5.11, ADR-300): a reader who may read the record sees it, and
one who may edit it edits it.

**INFERRED (br).** The links are tokens, named and addressed by the page, not addresses written into the form.
Survey123's inserted link is an address. Here a written address would carry whichever host the designer was opened
on, and a reader would hear a 140-character address read out (review 60). Survey123's own syntax was not
established from a public source.

**INFERRED (bs).** The thank-you's addresses became links here, not only the tokens. Before this, a publisher's
address in the thank-you was plain text, while the description and footer linked theirs (§5.2).

**Reviews.** The sixtieth review (ux-designer, 2026-12-20) returned *rework* on the first shape, which inserted an
address. The address widened a phone's page by 241 pixels and was read out whole. It also carried the designer's host
and led an anonymous sender to a refusal saying the answer *may have been deleted*. The tokens are its repair, with the
wrapping, the theme's link colour, a four-line box, the box's own undo kept, and one Turkish word for *answer*.
The sixty-first (2026-12-20) returned *rework* on the tokens: they were offered to every member signed in, not only
to one who can open the record, and the designer's buttons named a different link from the one the page shows. Both
are repaired, with the spaces after the caret taken into the insert and each link's direction its own.
The sixty-second (2026-12-21) accepted, with nits taken: the two links are taller targets, the hint says what the
tokens become, and the Arabic buttons quote with «».

### 5.28 A picture behind the page, and the answers' colours *(2026-12-20)*

Survey123's theme has a web page background picture, and `inputTextColor` and `inputBackgroundColor` among its form
colours. The settings sheet takes three more `graticula:` columns, and the designer's Appearance tab sets each:
- **`graticula:page_image`** is a picture uploaded with the form, drawn behind the page around the card. It covers
  the page and stays still while the card scrolls. It is checked as the header picture is (§5.1): a picture file
  named without a folder. It is kept on the device with the form, as the header picture is.
- **`graticula:input_color`** and **`graticula:input_text_color`** colour the boxes people type and choose in.

A pair hard to read is a notice, as the other pairs are (§5.1): the answer text on its box below 4.5:1.

**INFERRED (bt).** The picture and the answers' colours are drawn on a light page only, as the page colour is
(§5.2, INFERRED (d)). A dark page keeps its own. Colours checked against a light page say nothing about a dark one,
and a picture under dark text would be a guess.

**INFERRED (bu).** There is one page picture and no form background picture. Survey123's theme also has a picture
behind the form's content; behind questions, it competes with what people read.

**Reviews.** The sixty-first review (ux-designer, 2026-12-20) returned *rework*:
- a box that cannot be changed — read-only or disabled — kept the answer colour on the page's grey, which could fall
  to 1.1:1. It now keeps its own box colour, and the edge says the state;
- the example text in a box stayed the browser's grey. It is now the answer colour mixed with the box's, and the
  designer says when that mix is hard to read;
- the colours were set once. They now follow the device turning dark and light while the form is open;
- the designer's canvas now shows the answers' colours and the page picture;
- the hint names the lists people choose from, which take the colour, and not the round and square buttons;
- a picture named that is not among the form's files is said, for the page picture and the header picture alike.

The sixty-second (2026-12-21) returned *rework* on one line: a read-only box had lost its only cue. Its edge is now
dotted (a disabled one's is dashed), and a picture not found is said as a warning, with the box marked invalid. Not
taken: a sample word in the canvas's mock box.

### 5.29 The JavaScript embed API *(2026-12-20)*

Survey123's web app has a JavaScript API, `Survey123WebForm`, for a site that puts a survey on its own page and talks
to it: fill answers in, read them, submit, and hear it loaded, changed and sent. Its names were read on 2026-12-20 from
Esri's public developer documentation (the guide *Embed a survey using JavaScript* and the API reference for
`Survey123WebForm` and `Survey123WebFormOptions`).

The server serves **`/forms/api.js`**, a class **`GraticulaForm`** with the same option, method and event names:
- options `container`, `itemId`, `portalUrl`, `questionValue` (and its older name `defaultQuestionValue`),
  `hideElements`, `width`, `autoRefresh`, `mode` with `globalId` or `objectId`, `title`, `height`, `colorScheme`, and
  the callbacks `onFormLoaded`,
  `onFormSubmitted`, `onQuestionValueChanged`, `onFormResized` and `onFormFailed`;
- methods `setQuestionValue`, `getQuestionValue`, `getQuestions`, `submitForm`, `setMode`, `on`, `off`, the
  `setOn…` setters, and `destroy`;
- events `formLoaded`, `formSubmitted`, `questionValueChanged`, `formResized` and `formFailed`.

The options become the link parameters the page already reads (§5.3, §5.25), so a value the page refuses is refused
the same and said on the page. The form is the server's own page in a frame, and the two talk by `postMessage`, each
to the other's window at the other's origin only. Besides:
- The frame follows the height of the form's content, growing and shrinking, unless the site gives a height.
- It is drawn light or dark as the host's page declares (`color-scheme`), not as the visitor's device is, unless the
  site says `colorScheme`. A light site with a dark-mode visitor got a black slab (review 62).
- It is named for the form it holds unless the site gives `title`.
- A call made before the form is drawn waits for it. After `formFailed` it is refused with the failure's reason, and
  each call gives up after 30 seconds.
- `submitForm` resolves `{ sent, queued, errors }`. A record kept on the visitor's device to send later is `queued`,
  not sent, and `formSubmitted` is said only for a record sent. `errors` names each answer that stopped it.
- Numbers are numbers in the answers the host reads. `questionValueChanged` is said for what the visitor changes, not
  for what the host sets.
- Framed by another site, the page offers nothing to install: no offline panel, no skip link. A form it cannot open
  is one neutral line, *This form is not available here*, with no item id and no sign-in, and focus stays on the
  host's page.

Who may use it is three rules, each already decided elsewhere or below:
1. A site frames the page only when the administrator names it in `Graticula:EmbedOrigins` (§5.3). The page answers
   the site's hello at once; a site not named hears `formFailed` with `frameBlocked` five seconds after the frame
   loads, because the page never does.
2. A page of this server's own origin is answered for any form it can open. It can already do anything the page can.
3. **INFERRED (bv).** A page of another origin is answered only for a form shared with everyone, a new answer, and
   nobody signed in on the page. Otherwise it hears `formFailed` with `notPublic`, `notNew` or `signedIn`, and its
   calls are refused with the same word. What a visitor types into a public form is what the site that framed it may
   read. A member's records, and the answers their sign-in fills in (`${username}`, their e-mail), are not. The
   session cookie is `SameSite=Strict`, so a framing site of another *site* never has the member signed in; a sibling
   host of the same site does, and the third condition is for it. For the same reason a form not shared with everyone
   is usually not found at all from another site: the visitor is anonymous there, and the reason is `notFound`, not
   `notPublic`. That the form exists is not said.

**INFERRED (bw).** There is no `Survey123WebForm` alias, and the script is not at Survey123's address
(`/api/jsapi/`). A page moved from Survey123 changes its script tag and the class's name and nothing else. Giving
Esri's class name to another product's script would let a page believe it talks to Survey123.

**INFERRED (bx).** No `clientId`, `token` or `credential`. Survey123 needs a registered app and a token for a private
survey; rule 3 keeps another site away from private forms entirely, so there is nothing to sign in for. A private
form on a page of this server's own origin uses the member's own session.

**INFERRED (by).** The methods return Promises, `setQuestionValue` and `submitForm` included, where Survey123's return
nothing: a value refused is said (`{ errors: { question: why } }`), and `submitForm` says whether it sent. A page
written for Survey123 that ignores the return value works unchanged. `formSubmitted` carries `{ kind, values }`, the
answers on the form's first level, and not Survey123's `surveyFeatureSet`.

Not taken from Survey123's list: repeats (`addRepeat`, `deleteRepeat`, `getRepeatCount`), pages (`getPages`,
`goToPage`), `setGeometry` and `setGeopoint`, `setLanguage`, `setStyle` and `setTheme`, `validateForm`,
`onFormSubmit` and `onQuestionValidated`, `isDisabledSubmitToFeatureService`, and `hideElements`' `submit`,
`pageNavigation`, `modeIcon`, `leaveDialog` and `field:` parts.

**Reviews.** The sixty-second review (ux-designer, 2026-12-21) returned *rework*:
- the frame only grew, as the page measured its own viewport;
- `submitForm` said `sent` for a record kept on the device;
- a form that could not be opened took the focus from the host's page and showed the item id, the server's English
  and a sign-in link to another site's visitor;
- a call made before the form loaded never settled;
- the frame followed the device's dark mode rather than the site's.

It also found a failure refused with `notLoaded`, a 30-second wait on a refused frame, a fixed English frame title,
the offline panel in another site's frame, `submitForm` with no reasons, numbers as strings, and an inline message
kept from the page's translation. Each is repaired as described above.

The sixty-third (2026-12-21) returned *rework* on two:
- the frame was measured without the margins that collapse through the page's body, and was cut short;
- a frame appended before its address started the five seconds on its blank document, so a form slower than that
  was reported `frameBlocked` while it worked.

Both are repaired. A late hello now also clears `frameBlocked`. A refused frame says its height, a dark site declared
with the `color-scheme` meta tag is read, the error summary's message is translated apart from the form's labels,
and a Submit refused with no answer at fault says `notPublished` or `refused`.

The reasons a host can hear, in `formFailed` and in a refused call:

| Reason | Meaning |
|---|---|
| `frameBlocked` | The server does not let this site frame the page. |
| `notFound` | No such form, or none this visitor can open. |
| `viewOnly` | A Viewer signed in, on a form not shared with everyone (§5.24). |
| `signInRequired` | The link says `signIn=require` and nobody is signed in. |
| `offline` | The form is neither reachable nor kept on the device. |
| `notOpened` | The server refused the form for another reason. |
| `timeout` | The page answered, but the form was not drawn within a minute; for a call, no answer in 30 seconds. |
| `notPublic`, `notNew`, `signedIn` | Rule 3 above. |
| `notLoaded`, `unknownMethod`, `destroyed` | A call only: before the page answered, a name the page does not have, or after `destroy()`. |
| `notPublished`, `refused`, `formNotOpen` | In `errors['']` only: Submit with nothing wrong in an answer, on a form not published or a record the server refused; a value set while the form is not open for answers. |

The errors that name a question are sentences in the page's language, to show the visitor; only the error with no
question is a word to branch on.

The sixty-fourth (2026-12-21) accepted the embed with nits, taken: the reason list above, the Arabic plural of the
summary's heading, a blocked frame folded away rather than left as the browser's error page, and no empty band under
a refused frame's line.

## 6. Consequences

**Positive.** A form looks like the organisation's, as a Survey123 survey does, and each step is usable on its own.

**Negative.** A workbook moved to Survey123 Connect loses its appearance (§2 A). The theme is Survey123's
colours less the form's own background and text, and one picture behind the page rather than two (§5.28); its
gallery is §5.26's.

**State.** None new: the settings are in the form's workbook, the picture among the item's resources (ADR-264).

## 7. Conditions

1. The ux-designer reviews each step on desktop, phone and dark, in English, Turkish and Arabic.
   **DISCHARGED 2026-12-31.** Each step had its own review as it was built; this one walked all of them again together,
   read-only against the fixture, 1440 and 390, light and dark, in the three languages, over a form of 25 mixed questions
   with 30 submissions, an empty one and a themed one. It answered *rework*: one critical, five serious and ten minor
   findings, all repaired in the same round and drawn again in Arabic and Turkish at both widths, with axe-core clean:
   - **Critical.** Arabic respondents read the translation's plural rule itself in the summary of errors and in the
     countdown of the thank-you page. A counted sentence now goes through the reader of plurals.
   - **Serious.** Five paragraphs of Collaborate, Data and Overview, the theme names and five screen-reader names stayed
     in English; a choice's label had 50 px to be written in and now has a line of its own; a long English answer lost its
     beginning on an Arabic page.
   - **Minor.** A grid's headings wrap; the gallery's focus ring is on the link and not on the card; *Settings* no longer
     lands on *Delete*; hints, descriptions, addresses and code keep their own direction; a table row reads as one line; an
     empty repeat says so; *Recently changed* replaces a label shared with another place.
2. Each step keeps the offline client working: what a step adds to the page is kept on the device with the form
   (step 1: the header picture is among the media downloaded for offline use).
   **DISCHARGED 2026-12-31.** One form with what the steps added — the header's and the page's pictures, the theme, a
   description and footer, pictures on a question and on its choices, a list from a file, a ranking, a Likert row, a grid,
   an address, a rating, a signature and a repeat — was downloaded, and the browser taken off the network and reloaded:
   every picture, the colours and the list were there, the address box said that search needs a connection, and the
   submission waited on the device and arrived with its repeat row when the network came back. **One fault was found and
   repaired:** the page opened in English whatever language its reader had chosen, because the service worker turned away
   everything outside `/forms/` before it asked about the words it was written to keep. It now keeps the reader's words,
   the organization's language and the typeface files the page used (D-651), on the first visit too;
   `tests/studio-js/forms-worker.test.js` holds it. What stays online is said in the sections: a submission opened by its
   link, the address search, a list read from a layer, and the map behind a point.
3. Every string is in the five locales.
   **DISCHARGED 2026-12-31.** Of the catalog's words, 1,248 come from the form pages (`forms/*`, `form-*.js`,
   `app-galleries.js`). Each is in all five locales but two, which are the fill page's own Turkish and no English a reader
   sees.

## 8. Open points

- ~~INFERRED (a)–(ao) above, for the owner's confirmation.~~ **Confirmed by the owner 2026-12-18, all as written**
  (*"INFERRED'lerin hepsini kabul ediyorum"*). The text that marks them `INFERRED` is kept as the record of how each
  was reached.
- ~~INFERRED (ap)–(as) in §5.20 and (at)–(ay) in §5.21, for the owner's confirmation.~~ **Confirmed by the owner
  2026-12-19, all as written** (*"onayladım"*). The text that marks them `INFERRED` is kept as the record of how each
  was reached.
- ~~INFERRED (az)–(bc) in §5.22, for the owner's confirmation.~~ **Confirmed by the owner 2026-12-19, all as
  written**, each asked on its own: the numbers in the ring's colour, the time kept in the ring, the band on Forms'
  gallery only, and only the first location question added to Analyze.
- ~~INFERRED (bd)–(bf) in §5.23 and (bg)–(bk) in §5.24, for the owner's confirmation.~~ **Confirmed by the owner
  2026-12-19, all as written** (*"onayladım"*). The text that marks them `INFERRED` is kept as the record of how each
  was reached.
- ~~An administrator's *Shared with me* beside *My organization*, as Survey123 has (review 52): not built.~~
  **Corrected 2026-12-21.** Survey123 has no list named *Shared with me*. Review 52 read our code, not Survey123,
  and the sentence repeated its wording as a fact. Esri's documentation, read 2026-12-21 and not measured on a
  server, gives two places:
  - the *My Surveys* page, where a drop-down choice *Surveys I can submit* lists the surveys shared with the reader;
  - a separate *Organization* page, with an *All surveys* tab and a *Settings* tab, open to administrators and to
    any role that holds the Organization website privilege.

  An administrator there reaches both. Here the administrator's *My organization* takes the place of the shared
  list, which is (bd). Everything shared with an administrator is also in the organization's list. (bd) stands as
  confirmed on 2026-12-19. The owner was shown this difference on 2026-12-21 and asked only that this line be
  corrected (*"Yap"*). Sources:
  [Organization survey and settings management](https://doc.esri.com/en/arcgis-survey123/latest/get-started/organizationsettings.html),
  [Share surveys](https://doc.esri.com/en/arcgis-survey123/latest/analyze/sharesurvey.html).
- Not done in step 1: CAPTCHA. ~~Background pictures, input colours.~~ Built in §5.28.
- ~~INFERRED (bt)–(bu) in §5.28, for the owner's confirmation.~~ **Confirmed by the owner 2026-12-21, all as written** (*"Evet, (bl)–(by) da onaylı"*). ~~The thank-you's link to edit the
  response.~~ Built in §5.27.
- ~~INFERRED (br)–(bs) in §5.27, for the owner's confirmation.~~ **Confirmed by the owner 2026-12-21, all as written** (*"Evet, (bl)–(by) da onaylı"*).
  ~~Survey123's theme gallery and a theme copied from another survey.~~ Built in §5.26.
- ~~INFERRED (bo)–(bq) in §5.26, for the owner's confirmation.~~ **Confirmed by the owner 2026-12-21, all as written** (*"Evet, (bl)–(by) da onaylı"*).
- ~~INFERRED (bv)–(by) in §5.29, for the owner's confirmation.~~ **Confirmed by the owner 2026-12-21, all as written** (*"Evet, (bl)–(by) da onaylı"*).
- Not done in step 2: Survey123's link targets for its other apps. ~~The JavaScript embed API.~~ Built in §5.29. ~~The URL
  parameters `encodeUrlParams`, `width`, `signIn`, `open` and `version`.~~ Read since §5.25.
- ~~INFERRED (bl)–(bn) in §5.25, for the owner's confirmation.~~ **Confirmed by the owner 2026-12-21, all as written** (*"Evet, (bl)–(by) da onaylı"*).
- Not established from public sources (gap.md): the My Surveys card, Overview's layout, the Data page's filter, page
  navigation, the map question's controls, validation wording, and the JavaScript embed API. **Observed live on
  2026-12-18 (§4):**
  - the card;
  - Overview's layout: a chart of submissions over time is missing here;
  - the Data and Analyze layouts.

  Still not established: the filter's controls, page navigation, the map question's controls and validation
  wording. The embed API was read from Esri's developer documentation on 2026-12-20 (§5.29).
- ~~Data (§5.10): a repeat's rows have no column naming their submission, and choosing a submission does not filter
  them, as Survey123's related records do.~~ Built in §5.18.
- Seen live and not yet built:
  - Overview's chart of submissions over time;
  - the card's Records badge and its icon row;

## 9. Dependencies

**Depends on:** ADR-287 (the form is an XLSForm), ADR-353 (Forms is Survey123's website), ADR-264 (item resources), ADR-275 (the sites that may frame this server's pages).

**Depended on by:** ADR-361's `survey123` widget, written 2026-12-18 (ADR-361 §5.34).

## 10. Revisit triggers

- A survey's tabs or theme are observed on a portal where the account may open one, and differ from §5.
- An owner decision to move a form's appearance into Survey123's own form JSON.

## 11. Dissent

None recorded.
