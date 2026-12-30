# ADR-353 — Studio has apps: an app launcher, and Forms and Dashboards as Survey123's website and Dashboards' home

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — the shape is read from ArcGIS Enterprise 2025.2's own launcher, Survey123's website and the Dashboards home on a real portal (§4); the inside of a survey's tabs was not, because the account used could not open or make one there |
| **Decided** | 2026-12-13, by owner decision, in four answers the same afternoon (§1) |
| **Supersedes** | — |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

---

## 1. Context

The owner asked whether a form could be made with the assistant, and then: *"Aslında forms a studio içinden nasıl gidilir
bilmiyorum. Arcgis sağ tarafta ilave uygulamalar için bir düğme kullanıyor."* — they did not know how to reach forms from
Studio; ArcGIS keeps its apps behind a button at the top right. They were right that nothing on Studio's bar said forms
existed: a form was made from Content › New item › *Form (XLSForm)*, and found again as one row among every other kind
of item. A dashboard was the same.

Four answers settled it:

1. **The launcher's list.** Shown the 21 apps of a real Enterprise 2025.2 launcher (§4) and which of them Graticula
   answers, the owner chose *"3. Madde ama scene viewersiz"*: Map Viewer, Dashboards, Forms, Field Maps and Experience
   Builder — not Scene Viewer, which is on Studio's bar already.
2. **Forms is an app, not a filter.** A first build took *Forms* to Content's Mine with the Form filter on. The owner:
   *"Forms neden var olan formları da editleyebileceğim bir yapı açmıyor? Bana ait tüm formların listelendiği. Dashboard
   için de geçerli bu?"*, and then *"Hayır arcgis in survey123 ü gibi bir yapıdan bahsetmiştim."* — Survey123's website.
3. **Its scope:** *"Hepsi, Analyze dahil"* — the gallery, New, and a form's Overview, Design, Analyze, Data and Collaborate.
4. **Dashboards too:** *"Evet, Forms ile birlikte"* — a Dashboards home with My dashboards, Shared, and Create.

## 2. Alternatives considered

### Alternative A — Separate pages per app, as Survey123 and Dashboards are separate sites

**Argument for.** Survey123's website and the Dashboards home are their own applications, with their own bars. A page
of its own (`forms.html`) could be shaped exactly like them.

**Argument against.** Every part of a form's page already exists in Studio's single page — the Form panel, Results with
its filter, map, download and reports, Share, the Inbox, the designer — drawn into fixed ids by `console.js`. A second
page would have to load all of `console.js` or copy those parts, and a copy is the propagation failure D-130 records.

### Alternative B — Content, filtered (built first, rejected by the owner)

**Argument for.** Nothing new: Mine and the Form filter are addresses already.

**Argument against.** It is Content with a filter, and the owner said so (§1.2). The reader is in a list of every kind,
not in an app.

### Alternative C — Galleries as new views of Studio's page, and a form's item page with Survey123's tabs (chosen)

`/studio/forms` and `/studio/dashboards` are new screens of the same page; a card opens the item's own page, which for a
form now has Survey123's tabs. Nothing is drawn twice and no id exists twice.

## 3. Counterarguments to the preferred option

- **It is not a separate site.** Studio's bar stays above the Forms app, where Survey123 has its own. A reader moving
  between Survey123 and Graticula sees a different frame around the same content.
- **The item page now has two shapes.** A form's page has six tabs and every other document's two; a test or a reader
  that learnt one meets the other.
- **Analyze is the summary Results already drew, moved.** Survey123's Analyze has a chart per question with its own
  filter and chart types; this one has counts per choice and the lowest, highest and average of a number, and counts by
  the filter set on Data.
- **Feature layer is not on New form.** Survey123 offers a form from an existing layer's fields. This server made one
  only through the assistant's and MCP's `create_form`; offering it on the page would have meant repeating that rule in
  the browser, so it waited for a route of its own. It has one since 2026-12-31 (§5.6).

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Enterprise's launcher holds 21 apps, Survey123 at survey123.arcgis.com with `portalUrl` | Read on an organization's QA portal (2025.2) with headless Chrome, 2026-12-13 | owner-permitted QA portal; screenshot kept with the session, not in the repository |
| Survey123's home: *My Surveys / Organization*, cards, search, sort, *New survey*; its New page: Blank, Assistant, Template, Feature layer, Connect | Same, 2026-12-13 | same |
| Dashboards' home: *My dashboards / Shared dashboards*, *Create dashboard*, sort, filter | Same, 2026-12-13 | same |
| The inside of a survey's tabs | **Not observed**: the account could not open others' surveys (`share08`) and Survey123 refused to make one (*Unable to create a new survey*); nothing was left on the portal | — |
| Every part of a form's page already existed | `drawFormState`, `drawFormResults` (filter, map, download, reports, summaries), `drawFormShare`, `drawFormInbox`, `form-designer.js` | `console.js` |

## 5. Decision

1. **App launcher** (`app-launcher.js`), a 3×3 button at the top right of Content, Map, Scene and Dashboard pages, on
   Studio only: Map Viewer, Dashboards, Forms, Field Maps, Experience Builder. Field Maps takes the reader to Content
   with the Web map filter on and says that a map's Settings holds its tasks and offline areas; Experience Builder opens
   [deployment section 9](../deployment.md) in a new tab. *(2026-12-16: [ADR-361](ADR-361-studio-runs-and-builds-web-experiences.md)
   §5.9 — it opens Studio's own Experience Builder, the gallery `/studio/experiences`, a third beside the two below; the
   deployment page is reached from `docs/deployment.md` §9.)*
2. **Galleries** (`app-galleries.js`) at `/studio/forms` and `/studio/dashboards`, with `/shared` for what is shared with
   the reader: cards with the picture, title, owner when it is not the reader's, last change, sharing and (for a form)
   whether it is published; search, sort, *Show more* by 24. A form's card links to its tabs; a dashboard's to Open, Edit
   and Details.
3. **New form** offers Blank form (the designer), With the assistant (when the organization has one), and XLSForm
   workbook. New dashboard is New item's dashboard step.
4. **A form's page** has Overview, Design, Analyze, Data, Collaborate and Settings, each an address (`?tab=`). Design is
   the designer's own page. Overview keeps the item's information and the Form panel; Data is Results without its
   summary; Analyze is that summary, counted by Data's filter; Collaborate is who fills the form in, with the Share
   dialog, and the Inbox, which moved there from the Form panel. A reader who does not manage the form has Overview,
   Analyze and Data.
5. A form's and a dashboard's crumb is its app's gallery.
6. **A form can start from a layer** (added 2026-12-31, condition 3). `POST /admin/forms` takes `{title, layer: {service,
   layer}}` beside a workbook and a blank document. Each field a person may fill in becomes a question, the answers go to
   that layer, and the answer says how many questions were made and which fields were left out and why. The reading of the
   fields is one piece of code, `FormFromLayer`, that this route, `create_form` and `update_form` share. The layer is read
   as the caller, so the route gives nothing the caller could not already open. Studio offers it as *Start from a feature
   layer* in Add a form and as the *Feature layer* tile on New form. The list there holds the hosted layers the person
   manages, because a form is published onto a layer and publishing needs that right.

## Conditions

1. The ux-designer reviews the launcher, both galleries, New form and the form's tabs on desktop, phone, dark mode and
   Arabic, and every finding is fixed or answered here. ***(Discharged 2026-12-13.)*** The review (1440 and 390 pixels,
   light, dark and Arabic, on dev) said *rework* with eleven findings and three answers. **Fixed:** the launcher's sheet
   now follows its button in the page, so Shift+Tab returns to it (WCAG 2.4.3); it sits under the button's outer edge in
   Arabic and takes Home and End. A card with no picture keeps a 72-pixel band instead of a 16:9 box, which on a phone had
   left one card per screen. Cards are 280 pixels wide at least, so five links no longer wrap one alone. Phone links are
   44 pixels tall. The empty state spans the row, and search and sort wait until there is something to search. Arabic
   counts forms and dashboards in its six plurals (*نموذجان*, not *2 نموذج*). Design is a tab only: the second Design in
   the actions is gone. The panels' headings, which repeated the tab's name, are for screen readers. The bar marks no
   section on a form's or a dashboard's page, as on the galleries. **Answered, not changed:**
   - The type tile that leaves the header off Overview is what every item page does (`#docPagehead:not([data-tab="overview"])`), a map's included. Changing it for forms alone would make two headers.
   - "Forms" is translated and "Dashboards" is not, because the first is an ordinary word and the second is ArcGIS's product name, as Field Maps and Experience Builder are.
   - The header line *Form · 3 KB · owner root* and Results' *<b>1</b> submission* are older than this decision and shared by every item page. They are recorded as a translation fault of their own, not fixed here.
   - New form has no address of its own, so Back leaves Forms. This is left as it is, because the choices are one step from the gallery and lose nothing.
2. Console tests cover the galleries (Mine, Shared, search, the empty state, New form's three ways) and the form's tabs
   (each tab's panel, the address, a reader's three tabs), run locally (D-398). ***(Discharged 2026-12-13:***
   `AppGalleryScreenTests`, four tests, green against a fresh local fixture; the form tests that read Results open
   `?tab=data` now.)
3. *Feature layer* on New form, once the server has a route that makes a form from a layer's fields for the page and for
   `create_form` alike. **DISCHARGED 2026-12-31** — §5.6. The conformance tests of `create_form` and `update_form` pass on
   the shared code, and the page's own way was walked in a browser on the local fixture: a hosted layer chosen, the form
   made, its page opened, and the refusal with nothing chosen puts the focus on the list.

## 6. Consequences

**Positive.** Forms and dashboards are reached the way an ArcGIS user expects. A form's page is in the order Survey123
uses, and every part of it is the code that was already tested.

**Negative.** Two shapes of item page (§3). Analyze is thinner than Survey123's. Tests that opened a form's page and
looked for the Inbox on Overview now find it on Collaborate (it is in the page either way).

**Ports created.** None.

**State.** None. The launcher and the galleries read `/content/documents` and keep their filter and sort in the page
only; nothing new is stored in the catalogue or held at runtime.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | Readers coming from ArcGIS look for apps at the top right — the owner's own statement (§1) | stated by the owner |

## 8. Dependencies

**Depends on:** ADR-287 (forms), ADR-300 (Inbox), ADR-301 (feature report), ADR-320 (dashboards), ADR-321 (Experience
Builder), ADR-286 (Field Maps tasks), ADR-349 (languages).

**Depended on by:** —

## 9. Revisit triggers

- A survey's tabs are observed on a portal where the account may open one, and differ from §5.4.
- Survey123's or Dashboards' home changes its scopes or its New page.
- A third app (Scene Viewer, a Notebook, a StoryMap-like item) is asked for in the launcher.

## 10. Dissent

None recorded. The rejected first build (§2 B) is kept here because the owner rejected it, not because anyone argued for it.
