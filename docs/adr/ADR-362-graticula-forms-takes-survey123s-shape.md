# ADR-362 — Graticula Forms takes Survey123's shape, one visible part at a time

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — Survey123's behaviour is read from its public documentation and one public survey's page and item data (§4); the inside of a survey's tabs is still not observed on a live portal, as [ADR-353](ADR-353-studio-has-apps-forms-and-dashboards.md) §4 already says |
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

## 6. Consequences

**Positive.** A form looks like the organisation's, as a Survey123 survey does, and each step is usable on its own.

**Negative.** A workbook moved to Survey123 Connect loses its appearance (§2 A). The theme is four colours, not
Survey123's full set (form background and text, input colours, background pictures) or its theme gallery.

**State.** None new: the settings are in the form's workbook, the picture among the item's resources (ADR-264).

## 7. Conditions

1. The ux-designer reviews each step on desktop, phone and dark, in English, Turkish and Arabic.
2. Each step keeps the offline client working: what a step adds to the page is kept on the device with the form
   (step 1: the header picture is among the media downloaded for offline use).
3. Every string is in the five locales.

## 8. Open points

- INFERRED (a)–(d) above, for the owner's confirmation.
- Not done in step 1: Survey123's theme gallery and a theme copied from another survey, background pictures, input
  colours, CAPTCHA, the thank-you's link to edit the response, and `hide=description,footer,theme` (step 10).
- Not established from public sources (gap.md): the My Surveys card, Overview's layout, the Data page's filter, page
  navigation, the map question's controls, validation wording, and the JavaScript embed API.

## 9. Dependencies

**Depends on:** ADR-287 (the form is an XLSForm), ADR-353 (Forms is Survey123's website), ADR-264 (item resources).

**Depended on by:** ADR-361's `survey123` widget, to be written after this.

## 10. Revisit triggers

- A survey's tabs or theme are observed on a portal where the account may open one, and differ from §5.
- An owner decision to move a form's appearance into Survey123's own form JSON.

## 11. Dissent

None recorded.
