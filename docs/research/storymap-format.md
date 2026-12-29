# The ArcGIS StoryMaps and Instant Apps item formats, as observed

*Written 2026-12-29 for [ADR-384](../adr/ADR-384-studio-runs-and-builds-stories-and-instant-apps.md). Esri does not publish either format.* What follows was derived as
[dashboards-item-format.md](dashboards-item-format.md) and [web-experience-format.md](web-experience-format.md) were: by **reading data**, not
code. The data was the `items/{id}/data` answer, and the resource lists, of items their owners share with everybody on arcgis.com: 237 StoryMaps (136 stories, 51 briefings, 49
collections, one frame) and 114 Instant Apps of the public templates. The names of the blocks an author can make were checked against Esri's released Python library (`arcgis.apps.storymap`, Apache 2.0).
No script of either application was read ([CLAUDE.md](../../CLAUDE.md) §5). **Nothing below is copied from those items**, and none of them is committed anywhere.

What a block *does* is from the public help: <https://doc.arcgis.com/en/arcgis-storymaps/> and <https://doc.arcgis.com/en/instant-apps/>.

A statement marked `INFERRED` was not observed: it is this project's own choice, and ADR-384 §5.9 lists the choices.

## 1. The item

| | |
|---|---|
| Type | `StoryMap`, for all four kinds |
| Kind | in the keywords: `storymapbriefing` (and the older `alphabriefing`), `storymapcollection`, neither for a story |
| Published document | the item's data |
| Draft | an item resource, `draft_<13-digit time>.json`; the keyword `smdraftresourceid:<name>` says which |
| State | `smstatusdraft`, `smstatuspublished` or `smstatusunpublishedchanges`; `smpublisheddate:<time>` |
| Pictures, video, sound, files | item resources, named by the document's own `resources` |

An item that was never published has no data of use. Its draft is the only document.

## 2. The document

`{ root, nodes, resources, actions }`.

- **`nodes`**: blocks by id. Each is `{ type, data, config, children, dependents }`. `children` is an ordered list of ids, `dependents` a map from a role to an id. An id may also be named inside `data` (a
  picture's `image`, a slide's `contents`).
- **`resources`**: what blocks show, by id, each `{ type, data }`.
- **`actions`**: `{ origin, trigger, target, event, data }`: a button or a run of marked words, and what it does.
- **`root`** names the first node. Its type says what the document is: `story`, `briefing`, `collection` or `frame`.

```json
{ "root": "n-1", "nodes": {
    "n-1": { "type": "story", "data": { "storyTheme": "r-1" }, "config": {}, "children": ["n-2", "n-3", "n-4"] },
    "n-2": { "type": "storycover", "data": { "type": "minimal", "title": "The river", "summary": "", "byline": "" } },
    "n-3": { "type": "navigation", "data": { "links": [] }, "config": { "isHidden": true } },
    "n-4": { "type": "text", "data": { "type": "paragraph", "text": "It rises in the <strong>hills</strong>." } } },
  "resources": { "r-1": { "type": "story-theme", "data": { "themeId": "summit", "themeBaseVariableOverrides": {} } } } }
```

## 3. Blocks

In the order they are met most in the items read. *Held in* says where what is inside a block is named.

| Node | What it is | What its `data` says |
|---|---|---|
| `text` | words | `text` (limited HTML), `type`: `paragraph`, `h2`–`h4`, `quote`, `large-paragraph`, `bullet-list`, `numbered-list`; `textSize`, `textAlignment` |
| `image`, `video`, `audio`, `image360` | a file | the resource's id under the block's own name; `caption`, `alt`, `attribution`; `isExpandable`; a video's `autoplay`, `loop`, `hasControls` |
| `embed` | a web page or a player | `url`, `display` (`inline` or `card`), `embedType`, `embedSrc`, `title`, `description`, `thumbnailUrl` |
| `webmap` | a map or a scene | `map` (a resource) and over it `extent`, `viewpoint`, `center`, `zoom`, `mapLayers`, `isShowingLegend`, `search`, `timeSlider`, `viewPlacement` |
| `expressmap` | a map drawn in the story | `map` (a resource whose own file holds the drawings), `basemap` |
| `swipe` | two sides | `contents: { "0": id, "1": id }` |
| `immersive` | a sidecar | `subtype` (`docked-panel`, `floating-panel`, `slideshow`), panel size and place; children `immersive-slide`, each a narrative panel and its media |
| `carousel`, `gallery`, `grid`, `table`, `timeline`, `quiz` | several of something | children, or `cells`, or `items` over `cols` and `rows` |
| `tour` | places on a map | `type` (`guided-tour` or `explorer`), `subtype` (`map-focused`, `media-focused`, `grid`, `list`), `places[]` (`title`, `contents`, `media`, `featureId`), `map` (a `tour-map` with the points in `geometries`), or `dataDriven` for a layer |
| `button`, `action-button` | a link; a button that changes a map | `text`, `link`; the action is in `actions` |
| `chart` | a chart of its own numbers | `chart`: a `json` resource with ArcGIS's chart in `chartConfig` and its rows in `inlineData` |
| `large-number`, `pictograph`, `word-cloud`, `code`, `mobile-package` | one each | the number and its words; the icons; a `json` list of words; `content`; the item |
| `storycover`, `navigation`, `credits`, `attribution`, `separator` | the frame of a story | title, summary, byline; the links; who made what |

A block's `config` holds `size` (`standard`, `wide`, `full`, `float`), and `isHidden` where a block can be put away.

## 4. Briefings, frames, collections

- **Briefing**: the root's child `briefing-ui` holds `briefing-slide`s. Each has a `layout` (`cover`, `single`, `double`, `flexible`, each of these three also with `titleless-` before it, `section-single`, `section-double`,
  `full`), a `sublayout` (`3-7`, `7-3`, or for `flexible` a grid `{ cols, rows, items }`) and `contents` by number.
- **Frame**: the same, upright, with `frame-slide` and `frame-panel`.
- **Collection**: the root's child `collection-ui` holds a `collection-cover` and a `collection-nav` (its `type`, `tab`, `compact` or `bullet`, says how entries are listed) and, in its `data`, `items`: each names a
  resource, a `portal-item` or a `file-item`, or a node (a web page or a picture), with `customTitle`, `customSummary` and `customThumbnail`.

## 5. Resources, themes and words

- Types met: `image`, `portal-item`, `story-theme`, `webmap`, `video`, `express-image-data`, `expressmap`, `audio`, `json`, `file-item`, `feature-layer`, `image360`.
- `provider` is `item-resource` for a file of the item, or `uri` for one elsewhere (`src`).
- A theme is a `themeId` (six: *summit*, *obsidian*, *ridgeline*, *mesa*, *tidal*, *slate*) or a theme item, with overrides for the accent colour and the two typefaces. **The colours here are ours.** Esri's are not
  in the document and were not copied.
- Words are HTML of a few tags. A colour is a class, `sm-text-color-` and a name of the theme's or a hex. A link to a block is `#ref-<node>`.

## 6. Actions

`WebMap_UpdateData` (a button changes what a map shows), `ImmersiveSlide_ReplaceMedia` (words change what a sidecar's slide shows) and `Briefing_ShowAttachment` (words on a slide open a picture or a map over it).

## 7. Instant Apps

An app is a `Web Mapping Application`. Its keywords have `instantApp`, `configurableApp` and `sourceId#instant_app_<template>`, and its address is `/apps/instant/<template>/index.html?appid=<id>`. Its data:

```json
{ "source": "…", "folderId": null,
  "values": { "title": "Trees", "webmap": "…", "theme": "light", "legend": true,
    "legendPosition": { "position": "top-left", "index": 1 }, "datePublished": 1, "draft": { } } }
```

- `values` is one flat list of answers. A template reads the ones it knows. The same key means the same in all of them, which is why one reader serves every template.
- Answers not yet published are in `values.draft`, whole. Older items have a `draft` beside `values`.
- A switch is `true` or `false`; its place is the same key with `Position`, an object `{ position, index }`, or in older items a word. Whether it is open is the key with `OpenAtStart`.
- `webmap` or `webscene` says what is shown, and `type` which, where both are there. Several items are in `itemCollection`, `mapItemCollection` or `atlasMapIds`.
- A template has a default for each switch. Where an item says nothing, the default holds.
- `customCSS`, `customHeaderHTML`: free text of the author's.

Keys only Studio writes, all `INFERRED`, because no public item showed how the template keeps the same thing or because the template has no such setting: `chartsConfig.charts`, `countdownField`, `countdownOrder`,
`countdownNumber`, `countdownDown`, `insetsConfig.places`, `exhibitConfig.slides`, `sliderBy`, `managerLayers`, `reportLayer`, `attachmentLayer`, `filterLayers`, `portfolioLayout`,
`groupId`, `bufferConfig`, `magnifierConfig`, `languageSwitcherConfig.locales[].words`, and in a draft `graticulaTemplate`. ArcGIS ignores a key it does not know.
