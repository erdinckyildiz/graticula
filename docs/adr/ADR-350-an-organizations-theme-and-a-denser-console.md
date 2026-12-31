# ADR-350 — An organization's theme, and a denser console

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-12-13, by owner decision |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

On 2026-12-13 the owner had an outside design review made of Studio and Server: a pack of screenshots and a brief
(the architecture is fixed, the look is open) went to ChatGPT, and it came back as "Graticula Compact". It kept every
screen's structure and proposed three things:

1. **a denser console** — type a half to one pixel smaller, the larger gaps closed, no shadows, tabular figures in tables,
   shorter rows, 34-pixel controls;
2. **a new colour identity** — a dark green bar (`#172924`) and a teal accent (`#0f6d5f`) in place of the white bar and the
   blue (`#1565d8`) the owner chose on 2026-10-16 (*"teal falan da istemiyorum. bu renkler olsun"*), and, in a second
   pass, a page where **an organization picks its own bar and button colours and a logo**;
3. **a rule set for every screen** — the reader's question, what is shown first, what on request, the main action.

The owner's answer to the three, after reading the assessment: *"üçünü de yap, varsayılan mavi kalsın"* — do all three,
and the default stays blue. This ADR records how each was taken.

ArcGIS Online and ArcGIS Enterprise let an organization's administrator set its logo and colours (the home page's and,
in Online, the header's); Graticula had no such setting.

## 2. Alternatives considered

### Alternative A — Adopt the compact colours as the product's

**Argument for.** One look, no setting to build or test; the review argued the dark bar reads as calmer and more
"enterprise" than a white one.

**Argument against.** It reverses an owner decision the owner did not reverse: the blue was chosen by name two months
earlier, and the site, the Control Room and the showcase all wear it. The owner's answer said the default stays blue.

### Alternative B — Colours as a per-browser preference, like the dark theme

**Argument for.** No server work; the prototype the review sent stored the theme in `localStorage`.

**Argument against.** A brand is the organization's, not the reader's. Each member would see a different bar, and a new
member would see none of it. The review's own prototype said *"Theme saved in this browser"*, which is the bug.

### Alternative C — An organization setting with presets and two free colours (chosen)

**Argument for.** It is the shape ArcGIS gives its administrators; the default is Graticula's own look and stores nothing,
so an organization that never opens the page is exactly where it was; the review's green becomes one preset among
several rather than a decision forced on everyone.

**Argument against.** A free colour is a place for contrast to fail, and a logo is an upload: both need checks the
presets do not. §5 answers both.

### Alternative D — Free CSS, or a full palette editor

**Argument for.** Every organization could match its brand guide exactly.

**Argument against.** Every token in `console.css` carries a measured contrast ratio, recorded beside it. A palette
editor hands each organization the job of re-measuring all of them, and free CSS hands it the job of not breaking the
page. Two colours, with the rest derived and checked, is the most freedom that can still be promised to read.

## 3. Counterarguments to the preferred option

- **The dark theme gets a mixed result.** The organization's bar is drawn on the dark theme only when the bar is itself
  dark, and the organization's action colour replaces the accent on the light theme only, because a colour chosen for
  white text on a light page is rarely right on a navy one. So a forest-green organization in dark mode has a green bar
  and the dark theme's blue buttons. Deriving a dark-theme accent from the chosen one would be better; it was done
  2026-12-31 (condition 3), so that organization's buttons are green in dark mode too.
- **Server and System do not wear the theme.** An organization's administrator who is also the server's sees Studio in
  green and Server in white. That is deliberate (§5.3) and still a surprise.
- **Density is a taste the owner has approved twice before at a different setting.** The content rows' 104 × 70 pictures
  were the owner's choice of 2026-10-17 (*"estetik bir düzen"*); this makes them 72 × 48. The owner approved the density
  half as a whole; this item is named so it can be reversed alone.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Every colour the theme draws as text clears 4.5:1, and the mark and underline 3:1 | `AnOrganisationsThemeIsCheckedAndDrawnTests`: the bar's text and quieter text on five bars from white to near-black; the accent text on white and on its own soft ground for four action colours | `tests/Graticula.Host.Tests` |
| The page refuses what the server refuses | `org-theme.test.js` checks the same 4.5:1 rule and the same choice of white or ink | `tests/studio-js` |
| The compact proposal's colours pass AA | Measured 2026-12-13: accent on white 6.23, muted on paper 6.35, bar text 9.51–9.78, control edge 3.35 | this ADR's session |
| Graticula's own theme changes nothing | `/studio/org-theme.css` answers a comment and no rule when nothing is stored; screenshots of Content and Services before and after at 1440 | fixture 18750 |
| Theme and logo are stored per organization | `AnOrganisationsSettingIsKeptPerOrganisationTests` names `/admin/settings/theme` and both settings | `tests/Graticula.Host.Tests` |

## 5. Decision

### 5.1 The organization's theme

**Organization › Settings › Theme**, after General, for whoever holds `admin:manageServer` (as the other settings pages
are). It offers four presets — **Graticula** (the default: white bar, `#1565d8`), **Forest** (`#172924` / `#0f6d5f`, the
review's), **Navy** (`#20344b` / `#25598c`) and **Charcoal** (`#2b2e31` / `#464c53`) — and **Custom**: a bar colour and a
buttons-and-links colour. A live preview draws the choice; Save stores it and reloads the page's theme stylesheet.

- **Stored** as the organizational settings `theme` (JSON: palette and two colours) and `theme_logo` (a data address),
  through `GET`/`PUT /admin/settings/theme`. Graticula's own theme is stored as nothing.
- **Checked** on the server (`OrganizationTheme.Check`): a preset is stored with its own colours whatever came with it; a
  custom buttons' colour must clear **4.5:1 against white**, because it is the ground of white button text and the colour
  of links on white pages. The page checks the same rule before Save.
- **Derived, not chosen**: the bar's text (white or ink, whichever reads), its quieter text (the least mix that clears
  4.5:1), its hover and line, the underline and the mark (the action colour where it clears 3:1 on the bar, else the
  bar's text), the accent's soft ground and its text on that ground.
- **Drawn** by `/studio/org-theme.css`, which every Studio page loads last: custom properties, then the sections of
  `wwwroot/org-theme-rules.css` that read them — `@bar` only when a theme is set, `@logo` only when there is a logo. No
  file of that name exists, so the endpoint answers; `no-cache` with an ETag, as `console.css` is served.
- **Logo**: PNG, JPEG or WebP, up to 256 KB, recognised by its own first bytes (the type the browser claimed is
  ignored, and it is stored as what it is); **no SVG**, which is a document that can carry script. Its size is read from
  its header and it is drawn 28 pixels tall and 28 to 140 wide, in place of the graticule mark on wide screens. Served
  at `/studio/org-logo.img?v=<time set>` — an address with an extension, because an extensionless path under `/studio/`
  is a screen address and answers the page — kept for a year, a new logo being a new address.

### 5.2 A denser console

In `console.css`, in tokens where a token exists: body 15 → 14, section head 17 → 16, small 13.5 → 13, label 11.5 → 12;
gaps 12/16/22/32 → 10/14/18/24; `--lift` and `--lift-2` none; tabular figures in every table cell; table cells
15 → 10 pixels of padding; Content's media rows 14 → 10 and their pictures 104 × 70 → 72 × 48; a page head's and a
toolbar's controls 36 pixels tall above 720 pixels (the review's 34 is under the console's own 36). `--muted`, `--faint`
and every recorded contrast ratio are unchanged. The radii stay (5 and 8); the review's 3 pixels was a change of
identity, not of density. The map pages (Map Viewer, Scene Viewer, Dashboards) keep their own token copies unchanged.

### 5.3 Studio only

The theme is drawn on Studio's pages — the console under `/studio/`, Map Viewer, Scene Viewer and Dashboards — and not on
Server or System. The rules are scoped away from `[data-surface="server"]` and `[data-surface="system"]`; the stylesheet
is the same bytes under `/server/`, `/studio/` and `/system/`, because ADR-034 condition 2 holds the console's assets to
one copy across surfaces and `OneCopyAcrossSurfacesTests` checks it. That test's count of the page's own stylesheets
names `org-theme.css` as its one exception: it is not a second copy of the product's stylesheet but the server's rendering
of an organization's data. (The first version answered nothing under `/server/` and `/system/`; CI's conformance suite
refused it.) **INFERRED**, listed for the owner: ArcGIS's organization theme
dresses the portal and not Server Manager; System is the deployment's, not an organization's; and two looks tell the
operator which surface they are in.

### 5.4 The screen rules as a checklist

The review's per-screen rules are kept, translated, as
[docs/design/screen-checklist.md](../design/screen-checklist.md): a list a ux review checks a screen against, not a set
of decisions. A line that disagrees with an ADR loses to the ADR. One is rejected on arrival: *"when Layers or the
Assistant opens, the other panel closes"* in Map Viewer — ArcGIS Map Viewer keeps both panels open, ADR-259 chose that
layout, and the review's own prototype drew both open.

## Conditions

1. **A ux-designer review** of the Theme page and of the density, at 1440 and 390, light and dark, in English, German and
   Arabic, with its findings verified and answered. **DISCHARGED 2026-12-13.** The review (verdict *rework*) found ten
   things; each was checked against the code and the render, and all ten were real. Fixed: the viewers' phone menu, a
   `<details>`, kept the product's ink on a dark bar (1.17:1 on Forest); the locale bundles had not been rebuilt, so German
   and Arabic showed fragments ("Choose an Bilder"); focus fell to the page after Save and after Discard; the density's row
   rules widened the phone's content cards (175 → 223 pixels) and are now the wide layout's only; the preview drew on the
   page's ground and so lied in dark mode — it is on white and captioned *Preview, light theme*; the logo hint now says it
   sits on the bar's colour; the logo's sentence is cleared on Save; German's narrow *Select all* no longer shrinks under
   24 pixels. Answered without a change: *Custom starts from the colours shown* is the code's intent and the preview shows
   those colours at once, so a sentence saying so was not added; the custom swatch's three hex values are a picture, not
   tokens. Not judged by the review: axe (its loader was refused) and a screen reader by ear. The same pass found that Sign
   out sat 28 pixels below an 844-pixel phone since the ADR-349 pickers joined the drawer; its rows went from 48 to 44.
2. **A conformance test across two organizations**: one sets a theme, the other's `/studio/org-theme.css` is still empty.
   The unit test proves the setting names are organizational; this proves the endpoint reads the right one.
   **DISCHARGED 2026-12-31** — `AnOrganisationsThemeIsItsOwnTests` makes a second organization, themes the first, and
   reads `/studio/org-theme.css` as each: the first has its colours and the second's is empty.
3. **A dark-theme accent derived from the organization's**, or a recorded decision not to, after the owner has seen a
   themed organization in dark mode. **DISCHARGED 2026-12-31** — it is derived. `OrganizationTheme.DarkAccent` keeps the
   colour's hue and lightens it until it reads at 4.5:1 or better on every dark ground it is drawn on, and the dark
   theme's buttons, links and focus rings take it. Unit tests hold the ratio for every preset and for colours chosen to
   be awkward. The same work gave the themed page a band of its own: white text on it is at least 7.5:1. It also found
   two faults that predate it, both corrected: the app launcher's dots and the focus rings on a themed bar were drawn in
   the unthemed ink, and on a dark bar could not be seen. Both are white now on Forest in Studio, Map Viewer, Scene
   Viewer and Forms, light and dark.

## 6. Consequences

**Positive.** An organization can wear its own colours and logo without anyone editing a stylesheet; one that does not
is unchanged to the byte. The working screens hold more rows. The outside review's useful parts are in the product and
its colour proposal is a choice rather than an imposition.

**Negative.** Two more settings, a public endpoint per surface, and a stylesheet assembled by the server. A themed bar is
a second set of colours every new header control has to be checked against: a control added to the bar without a rule
in `org-theme-rules.css` keeps the product's ink and may vanish on a dark bar. The density change moves every screen at
once, so every screenshot in the docs is now slightly out of date.

**State.** Two rows of the platform store's `server_setting`, per organization (`theme`, `theme_logo`), shared by every
node and read on each request for `/studio/org-theme.css` and `/studio/org-logo.img`. Nothing node-local beyond the
rules file read once from `wwwroot`.

**Ports created.** None; no dependency.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | Organizations want their logo and colours on Studio more than on Server | INFERRED (§5.3) |

## 8. Dependencies

**Depends on**: ADR-187 (the top bar), ADR-204 (organizational settings), ADR-255 (the header layout), ADR-259 (Map
Viewer's layout), ADR-349 (every word on the page in six languages).

**Depended on by**: —

## 9. Revisit triggers

- An organization asks for its theme on Server, or for a third colour.
- A control is added to the bar and found unreadable on a themed bar.
- The owner asks for the content rows' larger pictures back.

## 10. Dissent

The outside review recommended the green as the product's own colours. The owner kept blue; the review's position is
recorded here and lives on as the Forest preset.
