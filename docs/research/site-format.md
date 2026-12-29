# The ArcGIS Hub and Enterprise Sites item format, as observed

*Written 2026-12-29 for [ADR-386](../adr/ADR-386-studio-runs-and-builds-sites.md). Esri does not publish the format as a specification.* What follows was derived as
[storymap-format.md](storymap-format.md) was: by **reading data**, not code. The data was the `items/{id}/data` answer of 416 sites and pages their owners share with everybody on arcgis.com; 408 of them
have a layout and are read, 8 have none. No script of either application was read ([CLAUDE.md](../../CLAUDE.md) §5). **Nothing below is copied from those items**, and none of them is committed anywhere.

What a card *does* is from the public help: <https://doc.arcgis.com/en/hub/> and <https://enterprise.arcgis.com/en/sites/>.

A statement marked `INFERRED` was not observed: it is this project's own choice, and ADR-386 §5.9 lists the choices.

## 1. The items

| | ArcGIS Hub | ArcGIS Enterprise Sites |
|---|---|---|
| A site | `Hub Site Application` | `Site Application` |
| A page | `Hub Page` | `Site Page` |

The document is the same for both. A site's keywords hold `hubSite` and its name as `hubsubdomain|<name>`; a page's hold `slug|<address>`. A draft that is not published yet is a resource of the item,
`draft-<13-digit time>.json`, with the keyword `state:hasUnpublishedChanges` `INFERRED` (public items show the keyword and not the file).

## 2. The document

`{ catalog, catalogV2, values, feeds }`.

- **`catalog.groups`** is the list of groups whose items are the site's. Newer documents say it in **`catalogV2`** too: `scopes.item.filters[].predicates[].group`, a string, a list or `{ any, all }`.
  Where both are there, `catalogV2` is the newer.
- **`catalogV2.collections`** are the tabs of the site's search, each `{ key, label, scope, displayConfig.hidden }`. A type there may be a family: `$dataset`, `$document`, `$appAndMap`, `$application`.
- **`feeds`**: templates for the data feeds, `dcatUS11`, `dcatUS1X`, `dcatAP201`, `dcatAP2XX`, `rss2`. A value may hold `{{name}}`, `{{path:turn}}` and `{{path || other}}`.
- **`values`**: `title`, `subdomain` (the site's name), `defaultHostname`, `customHostname`, `theme`, `pages` (`{ id, title, slug }`) and `layout`. A page has `slug` and `sites` in place of `subdomain` and `pages`.

## 3. The layout

`layout = { header, footer, sections }`.

- A section is `{ containment: "fixed" | "fluid", isFooter, style, visibility, rows }`. `style` has `color` and `background` (`color`, `image`, `fileSrc`, `cropSrc`, `isFile`, `transparency` 0 to 100, `position`).
- A row is `{ cards }`. A card is `{ component: { name, settings }, width, showEditor }`, and the widths of a row are twelfths.
- The header's settings: `headerType` (`default`, `prominent`, `custom`, `none`), `title`, `logo`, `fullWidth`, `menuLinks` (`{ name, url, newTab }`), `socialLinks`, and `markdown` for a custom one.
- The footer's: `footerType` (`none`, `custom`) and `markdown`.

A field called `markdown` holds HTML with a few Markdown marks left in it by older editors.

## 4. The cards

| Name in the document | What it is |
|---|---|
| `markdown-card` | words, as HTML |
| `image-card` | a picture: `fileSrc`, `cropSrc`, `alt`, `caption`, `hyperlink`, `display.reflow` |
| `jumbotron-card` | a banner: `header`, `subheader`, colours, a picture behind it, `showSearch` |
| `category-card` | an icon and a word that lead to a search |
| `items/gallery-card`, `hub-gallery-card`, `arcgis-hub-gallery-card`, `hub-item-gallery-card` | items, by `query` or by `entityIds` |
| `search-card` | the site's search box |
| `summary-statistic-card`, `arcgis-stat-card` | one number, typed or counted from a layer |
| `chart-card` | bars, columns, lines or a pie from a layer, or a drawing of the old kind held as JSON |
| `webmap-card`, `survey-card`, `app-card` | a web map or scene, a form, an app |
| `iframe-card`, `embed-card` | another page or a video |
| `featured-dataset-card`, `contact-card`, `social-media-card`, `umbrella-hub/sign-in`, `sign-up-card` | what the name says |
| `spacer-card`, `umbrella-hub/vertical-spacer` | empty room |
| `follow-initiative-card`, `event-list-card` | Hub's own followers and events |

## 5. Links inside a site

A link of a site is written as `/search?q=…`, `/pages/<address>`, `/datasets/<id>`, `/documents/<id>`, `/maps/<id>`, `/apps/<id>`, or as the same with the site's own host before it. An id may be followed by `_<layer>` and by the
item's name before it (`owner::name`), which is not an id and cannot be found here.
