# ADR-360 — Studio takes Portal's shape, in its own look

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM`. The shape comes from ArcGIS Enterprise 2025.2's own portal, looked at on a real portal on 2026-12-17 (§4). The owner set the direction and not the details; every detail is `INFERRED` and listed in §5 for confirmation |
| **Decided** | 2026-12-16, by owner decision on the direction: *"Uygulamayı biraz daha ArcGIS Portal'a benzetebilir miyiz? Studio tarafını. Dashboard'a yaptığımız gibi"*, then *"bunu gece modunda yap"*, then *"Birebir aynı olsun demiyorum. Ama dashboard'a yaptığımız gibi yapalım"* |
| **Amends** | [ADR-101](ADR-101-studio-is-walked-the-way-a-portal-user-walks-it.md) (Studio's landing screen); [ADR-187](ADR-187-primary-navigation-is-a-top-bar.md) (a sixth top-bar entry, *Home*); [GRATICULA-HYBRID.md](../design/GRATICULA-HYBRID.md) (the scopes of Content leave the left column for the page band, §5 b) |
| **Supersedes** | — |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

---

## 1. Context

On 2026-12-16 the owner asked for Studio to look more like ArcGIS Portal, *as we did for the dashboard*. That
earlier work is [ADR-354](ADR-354-the-dashboard-designer-takes-arcgis-dashboards-shape.md) and
[ADR-355](ADR-355-a-dashboard-is-drawn-in-its-authors-look.md): the designer took ArcGIS Dashboards' *shape*, and the
cards were made more visual, while the product kept its own colours and type. The owner then said the result should
not be identical to Portal. So this decision has the same scope as those two: Portal's shape, Graticula's look.

Studio's navigation already followed Portal: Content, Map, Scene, Groups and Organization in a top bar
([ADR-187](ADR-187-primary-navigation-is-a-top-bar.md)), and a Content page with a left column
([ADR-101](ADR-101-studio-is-walked-the-way-a-portal-user-walks-it.md),
[ADR-102](ADR-102-the-studio-item-is-one-page-and-every-setting-has-one-home.md)). Screenshots of the showcase taken on
2026-12-16 showed what made it read as unlike Portal:

- **No pictures.** A dashboard's slot said `APP`. A web map saved by Pro, by the assistant or through the portal API had
  a hatched empty slot. A layer's picture was a few dots on white, because the server draws a layer on a transparent
  ground ([D-58](../architecture-debt.md)).
- **No home page.** Studio opened on Content. Portal opens on Home.
- **No grid view.** Content and Groups were tables only. Portal offers a grid of cards on both.
- **No page band.** Portal heads Content and Groups with a coloured band that carries the page's name and its scopes.

## 2. Alternatives considered

### Alternative A — Leave the structure and add pictures only

**For.** It changes the least, and pictures were the most visible gap.

**Against.** The owner asked for Portal's shape as on the dashboard, and the dashboard work changed structure
(ADR-354). Pictures alone leave Studio opening on a table, with no home page and no grid.

### Alternative B — Portal's shape over Studio's existing screens, in Studio's colours and type (chosen)

**For.** This is what ADR-354 did for the dashboard. Every row, filter, menu and address stays as it is; the new parts
are a home page, a card layout of the same rows, the band, and pictures. Nothing in the data or the API changes except
one field in a listing (§5.1).

**Against.** Two places where the owner earlier approved a different arrangement move: the landing screen (§5 a) and
the Content scopes, which the Hybrid reference put in the left column (§5 b). Both are `INFERRED`.

### Alternative C — Copy Portal's look as well

**For.** It is what Portal users know.

**Against.** The owner said *not identical*. It would also be against CLAUDE.md §5: Portal's colours, its typeface and
its iconography are its own. Studio keeps its blue ([GRATICULA-HYBRID.md](../design/GRATICULA-HYBRID.md)) and IBM Plex
([ADR-359](ADR-359-studio-is-set-in-ibm-plex.md)).

## 3. Counterarguments to the preferred option

- **Home is one more screen between the reader and the list they use most.** Content is one click away from Home, and
  Home's first shelf is the reader's own recent items. Portal makes the same choice.
- **A layer's picture now sits on a drawn grid.** The grid is a graticule, the net of meridians and parallels the
  product is named for, so the picture claims no geography it does not have. A basemap under it would be more like
  Portal, but the server would have to fetch tiles from somewhere else to draw it.
- **The cards are the table's rows laid out by CSS.** Under them is still a table. Screen readers read a card as a row
  of cells. The phone layout has done this since 2026-11-02.
- **A web map's cover is its first layer, not the map.** The map's own picture is taken when it is saved in the Map
  Viewer ([ADR-119](ADR-119-a-web-map-has-a-description-and-a-picture.md)). Until then the first layer this server draws
  stands in for it, and the item page says so in the picture's text alternative.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Portal's top bar is Home, Gallery, Map, Scene, Groups, Content, Organization; Home is the landing page | Signed in to ArcGIS Enterprise 2025.2 and opened `home/index.html` | QA portal, 2026-12-17; screenshots kept outside the repository |
| Portal's Content page has a coloured band with *Content* on the left and *My content, My favorites, My groups, My organization* on the right; folders and filters in a left column; a Grid/List switch and a sort beside the count | `home/content.html`, grid view | same |
| Portal's Groups page has the same band: *Groups*, then *My groups, Featured groups, My organization's groups* | `home/groups.html` | same |
| Portal draws an item without its own picture with a type picture, and a group without one with a letter tile | Content and Groups pages | same |
| A web map listing carried no picture for maps saved outside the Map Viewer | `GET /content/webmaps` on the showcase, 2026-12-16: the maps the assistant made had `thumbnail: null` | showcase |
| A layer's picture is a transparent PNG | `/admin/thumbnail` answered RGBA with `(0,0,0,0)` at the corner | local fixture, 2026-12-17 |

## 5. Decision

1. **A web map without its own picture is listed with a cover.** `GET /content/webmaps` adds `cover`: the first of the
   map's layers that this server serves as a FeatureServer layer, as the path its picture is asked for by
   (`/rest/services/{service}/FeatureServer/{n}`). It is null when the map has its own picture or no such layer. The list
   row, the item page and Home draw that layer's picture in the map's slot.
2. **An app or a service definition has a drawing of its kind.** A dashboard's panels, a form's fields, a story's
   picture and lines, an app's window, a scene's blocks, a stream's pulses, a locator's pin, a network's nodes, an MCP
   catalog's tools, and a link's chain. Each is in one of six colour families, light and dark. A file keeps its letters.
3. **A layer's picture is laid on a map paper with a faint graticule**, in light and dark.
4. **Content and Groups can show cards.** A List/Cards switch beside the list keeps the choice in the browser. Cards are
   the same rows, laid out by CSS, so selection, menus, order and filters do not change. Not offered on a phone, whose
   rows are already cards.
5. **Home.** Studio opens on Home: the organization's name and description on a band with a search box; tiles for what
   the reader may make (Map, Scene, Dashboard, Form, New item); the reader's eight newest items; the eight newest items
   others shared with the organization, a group or the public; and the reader's groups. It invents no *featured* list,
   because nothing here can choose one.
6. **The page band.** Content and Groups are headed by a band in Studio's accent, with the page's name on the left and
   its scopes as tabs on the right. On a phone the head is as before and the scopes are in the filter sheet. Below
   1,100 pixels the title takes the band's first row and the tabs its second, because Content's five scopes do not fit
   beside the title in every language. The current tab is marked by a white bar under it as well as by its ground and
   weight. On Groups the band is the page's width and the search and New group sit under it.
7. **The top bar fits six entries** from 721 pixels up: the search box narrows, the Assistant button becomes its icon
   below 1,240 pixels, and below 940 pixels the mark stands for the product's name.
8. **Above its 1,720-pixel ceiling the workspace is centred**, as Portal's pages are *(added 2026-12-16, from the owner's
   screenshot at about 2,560 pixels, where Home sat at the left with a third of the window empty on the right)*. The
   ceiling keeps a line of prose readable; it was never centred, and nothing wider than it had been looked at.
   Above 1,760 pixels the two-step notice is drawn as a box, since it no longer reaches the window's edges.
9. **A map or layer with nothing to draw is the map paper with nothing on it** on Home and the cards, not a hatched box
   with a dash. A service that refuses to draw keeps its word (*no query*, *stopped*).

`INFERRED`, and **CONFIRMED 2026-12-31 by the owner, asked for all of them together**:

- a. Studio opens on Home rather than on Content.
- b. Content's scopes (Everything, Mine, From my groups, Organization, Public, Favorites, Recycle bin) move from the left
  column, where the owner's Hybrid reference put them on 2026-10-16, to the band.
- c. The band is Studio's accent blue, not Portal's.
- d. Home shows recent and shared content instead of Portal's *featured* content, and has no Gallery.
- e. The list stays the default; cards are a choice.
- f. A layer's picture sits on a graticule rather than on a basemap.
- g. Home's shelves hold eight items each, and a group shelf holds six groups.

## 6. Consequences

**Positive.** Studio opens on a page with the organization's name and pictures, as Portal does. The content list can be
read as pictures. Maps made by Pro and by the assistant have a picture from the start.

**State.** None in the catalogue. The List/Cards choice is kept in the reader's browser (`localStorage`), per browser and not per member. A map's cover is read from its document at each listing and not stored.

**Negative.** One more screen and one more top-bar entry. The Content scopes move, against an earlier approved
reference (§5 b). `/content/webmaps` reads each picture-less map's layer addresses once more per listing.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | ArcGIS Enterprise 2025.2's portal, as observed, is the shape the owner meant | `INFERRED` from the owner's sentences (§1) |

## 8. Dependencies

[ADR-354](ADR-354-the-dashboard-designer-takes-arcgis-dashboards-shape.md) and
[ADR-355](ADR-355-a-dashboard-is-drawn-in-its-authors-look.md) (the approach), [ADR-187](ADR-187-primary-navigation-is-a-top-bar.md)
(the top bar), [ADR-119](ADR-119-a-web-map-has-a-description-and-a-picture.md) (a map's own picture),
[ADR-359](ADR-359-studio-is-set-in-ibm-plex.md) (the type).

## 9. Revisit triggers

- The owner rejects one of the `INFERRED` points of §5.
- Studio gains a way to choose featured content, which would give Home a shelf of its own.

## 10. Dissent

None recorded.

## 11. Conditions

1. **The owner confirms or rejects the seven `INFERRED` points of §5.** **DISCHARGED 2026-12-31**: confirmed as built, all seven.
2. **A design review of Home, the cards and the band, in light and dark, at desktop, tablet and phone widths**, with
   every finding fixed or answered. **DISCHARGED 2026-12-16** — three ux-designer reviews on the local fixture (Home;
   Content's band and cards; Groups and the top bar), each with the verdict *rework*, then fixed and measured again.
   Fixed: a Turkish plural that swallowed the text after it, focus rings on the Home banner, Home cards, content-card
   pictures and group cards, the Groups band squeezed beside its toolbar (192 pixels wide at 1,024), the band's scopes
   cut at 800 pixels, the current tab told apart only by weight in dark, scope counts and the pressed List/Cards
   button below contrast, "Organization" cut in the top bar at 721–800 pixels, the select-all word that was not the
   checkbox's label, no card-level mark on a ticked card, group-card labels left in English, and two names built from
   pieces that stayed half English (the account button, a group's *read items*). Answered, not changed: the selection
   box covers a corner of a drawing, which is decoration while the box is a control in a fixed place; a sparse layer's
   picture stays 3:2, the list's ratio, because the graticule is the point of an empty one; the folder chips above the
   list below 1,100 pixels and a 12-pixel sideways scroll from the two-step notice below 760 pixels came before this
   decision and are not its.
3. **The Organization pages take the band too**, or the owner decides they should not. They have a strip of their own
   (Members, Settings) that is drawn by `drawSubpages`, and were left as they were. **DISCHARGED 2026-12-31** — they take
   it. The strip is the band, with the organization's name at its start, and was measured at 1,440 pixels in English and
   1,000 in Turkish, light and dark, with a themed organization, and on a phone in Arabic: no text is cut, no row
   overflows and every word meets its contrast.
