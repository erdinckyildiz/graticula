# ADR-384 — Studio runs and builds stories, briefings, collections and Instant Apps

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on reading the items (measured on public ones) · `MEDIUM` on what Studio writes, which no ArcGIS application has opened · `MEDIUM` on §5.9 |
| **Decided** | 2026-12-29, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.9 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

ArcGIS Enterprise comes with StoryMaps and Instant Apps. Graticula kept both kinds of item, shared them and copied them between servers, and could
open neither: a member who moved a portal here found their stories in the content list and a page that said so. Dashboards
([ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md)) and Experience Builder ([ADR-361](ADR-361-studio-runs-and-builds-web-experiences.md)) items already run and are made in Studio.

## 2. Alternatives considered

### Alternative A — send the reader to arcgis.com

**For.** Nothing to write. **Against.** arcgis.com cannot read an item of this server, and a closed network has no arcgis.com.

### Alternative B — formats of our own

**For.** They would be simpler. **Against.** What people already made would not open, which is the whole of the need.

### Alternative C (chosen) — ArcGIS's items, read from data, drawn and written by Studio

## 3. Counterarguments to the preferred option

- **Neither format is published.** They were derived from the data of public items, as the other two were ([storymap-format.md](../research/storymap-format.md)). A block nobody shared was not seen.
  What Studio does not know is kept as it came, and the page says that a block is not shown.
- **A second and a third page builder.** The story builder edits the page in place and shares the pictures, charts and maps the other pages draw with. Instant Apps have no page of their own at
  all (§5.7).
- **Content of other sites inside our pages.** §5.4: nothing is shown until an administrator names the site.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The StoryMap document's shape | 237 public items: 136 stories, 51 briefings, 49 collections, one frame. Every block type in them is drawn or named | [storymap-format.md](../research/storymap-format.md) §1–6; 2026-12-29 |
| An Instant App is a flat list of answers | 114 public items of the published templates, all of them turned into a page without an error | storymap-format.md §7; `tests/studio-js/instant-core.test.js` |
| The names of the blocks | Esri's released Python library, `arcgis.apps.storymap` (Apache 2.0) | read 2026-12-29 |
| Safari plays no video from an answer without byte ranges | Apple's *Creating Video for Safari on iPhone*; RFC 9110 §14 | public documents |
| The tools work on a map and in a scene | Floors, magnifier, ring, pictures, turning globe, viewshed and languages used in Chrome on a local fixture, at 1440 and 390 px, in English, Turkish and Arabic | measured 2026-12-29 |

## 5. Decision

### 5.1 The items are ArcGIS's

A story, a briefing, a collection and a frame are `StoryMap` items; an Instant App is a `Web Mapping Application` with ArcGIS's keywords and address. Studio reads them and writes
the same. What it does not understand it keeps.

### 5.2 One page for the four kinds

`/studio/story.html?id=` draws a story as a page to scroll, a briefing and a frame as slides, and a collection as its list and the thing chosen. The words are cleaned as every word a member wrote is
([ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md) §5.3): no script, no style, a few tags. A map is drawn by the page's own library; a dashboard, an experience, a scene or a form is a frame of this server's own page.

### 5.3 Files

A picture, a video, a sound or a document is a resource of the item, answered with byte ranges.

### 5.4 Other sites

**Sites in stories and apps** (*Server › Settings › General*, `GET` and `PUT /admin/settings/content-origins`) is a list of web origins an administrator allows. It is empty at first. Their pages, pictures and
videos may then be shown inside a story, an experience or a dashboard; everything else is a link that opens in its own tab. The list is in those three pages' `Content-Security-Policy` (`frame-src`, `img-src`, `media-src`) and at
`/studio/content-origins.json`, so that a page can draw a link where the browser would refuse a frame without a word.

These three pages, and the scene's embed view, may be framed by this origin (`frame-ancestors 'self'`): a story shows a dashboard. No other page may.

### 5.5 Who

Reading is the item's own sharing. Changing it is its owner's, an administrator's, and a shared-update group's, as any item's is.

### 5.6 The story builder

*Edit* opens the same page to be changed. Words are typed where they are read; every other block is chosen there and set in a panel beside it. It saves by itself into the item's draft, and **Publish** writes what
readers get. Undo and redo go through the whole visit. A file nothing names any more is deleted at publishing.

Before it writes, the page reads the draft again and compares it with the one it last knew. If somebody else changed it, or the author's other tab did, nothing is written and the page says so. The time the
item was changed cannot be used for this: writing a file of an item does not move it. A saving that fails is tried again, and said, until it succeeds.

The dashboard, experience and form designers had the same fault and overwrote without a word. They now compare in the same way; there a second *Save* puts the author's own version in its place
([ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md), [ADR-361](ADR-361-studio-runs-and-builds-web-experiences.md), [ADR-287](ADR-287-a-form-is-an-xlsform-filled-online-or-off.md)).

A block with nothing in it is shown to the author and not to a reader. *Check* lists what is missing: a picture without a description, a heading level left out, a link that names nothing.

When the draft was changed elsewhere the page stops: nothing can be typed any more, and it offers to reload or to copy the words that were not kept.

A reader without the right to an item, or one that is not there, gets a page that says which it is, with *Sign in* that returns to the same address. The dashboard, experience and app pages answer in the same way.

### 5.7 Instant Apps are drawn as an experience

An app's answers are turned into an experience document (`instant-core.js`) and drawn by the experience page. Its map, table, search, print, editor and the rest are therefore the ones
[ADR-361](ADR-361-studio-runs-and-builds-web-experiences.md) already has, in one place. What experiences have no widget for is in `instant-widgets.js` and `instant-tools.js`. Twenty-two templates are offered;
an app of another one is drawn as *Basic*.

The templates are chosen from a list in groups, each with a sketch of what it draws. What a template cannot do without (a layer for *Nearby*, a field for *Countdown*) is asked in its form; publishing is refused
until it is there, and the page goes to the question. A reader never sees an empty tool: one whose layer is missing is left out.

The settings are one form and a preview of the app beside it. On a small screen one of the two is shown at a time. The form asks only for what the app draws. As in ArcGIS, the template can be changed and the answers stay.

Studio's *New item* and its home pages make all of them, and the content list tells a story from a briefing, a collection and an app.

### 5.8 ArcGIS's addresses

`/apps/storymaps/stories|briefings|collections/{id}`, `/stories|briefings|collections/{id}` and `/apps/instant/{template}/index.html?appid={id}` open the item here.

### 5.9 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) **The themes' colours.** Six themes are named in the items; their colours are not. Studio has its own for each name.

(b) **A story's page width, spacing and motion** are Studio's. A reader who asks for less motion gets none.

(c) **Keys only Studio writes** in an Instant App (storymap-format.md §7): the public items did not show how ArcGIS keeps the same answers, or its template has no such setting.

(d) **The languages of an app** are kept in `languageSwitcherConfig.locales[].words`. The one public app with the switcher showed the list of languages and no words. A language without a word shows the app's own.

(e) **A template's older settings** (`customCSS`) are kept and not applied: a style sheet of the author's could cover or imitate anything on the page. The author's header is cleaned first.

(f) **A scene's search is a panel**, not a box over the scene, because its answers are listed in it.

(g) **The ring around a place** also counts what is in it, layer by layer. ArcGIS's draws it.

(h) **The globe that turns** moves in steps for a reader who asks for less motion, and always has a button that stops it.

(i) **The floor filter opens a building on its ground floor**, the level whose order is nearest zero. It needs a map whose floors were set in ArcGIS (`mapFloorInfo`): Map Viewer here does not set them.

(j) **This origin may frame the three content pages and the scene's embed view** (§5.4).

(k) **A frame** (`frame`), StoryMaps' upright briefing, is read and changed as a briefing. *New item* does not make one.

(l) **The language chosen in an app is that app's.** It goes before the organization's default ([ADR-351](ADR-351-an-organizations-default-language-and-number-format.md)) and the reader's own choice, on that page only, and the browser keeps it.

(m) **The corners of a scene do not turn round in a right-to-left language.** The app places its tools by the author's corner (top left, bottom right), as ArcGIS's settings name them.

## 6. Consequences

**Positive.** All four of ArcGIS Enterprise's own builders' items open here and are made here, on a closed network too.

**Negative.** §3's. Two formats to follow by hand when Esri changes them.

**State.** Documents and files in the item, as for every item. The list of §5.4 in the server's settings, held by each node for as long as the style sources are.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-320 and ADR-361 (the pages and widgets), ADR-275 (framing the scene), ADR-374 (oriented imagery), ADR-094 (the other list of origins).

## 9. Revisit triggers

- Esri publishes either format.
- A public item has a block or an answer the pages do not know.
- Somebody needs to set a map's floors in Map Viewer.

## 10. Conditions

1. The screens pass the interface review (ADR-034). **DISCHARGED 2026-12-29.** Two rounds for stories and two for Instant Apps. The second round found one critical and three serious faults in stories and ten serious ones in
   Instant Apps; all of them, and the minor ones, are repaired and measured again with the reviewers' own scripts.
2. A story and an Instant App made in Studio are opened by ArcGIS's own applications, from an ArcGIS portal they were copied to.
