# ADR-347 — MCP changes existing items

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` that each tool is the REST call Studio's own screen makes, as the caller · `MEDIUM` for the defaults of §5.7 (INFERRED) |
| **Decided** | 2026-12-12 |
| **Supersedes** | — (extends [ADR-345](ADR-345-mcp-makes-forms-web-maps-and-dashboards.md) and [ADR-341](ADR-341-an-ai-client-reaches-graticula-over-mcp.md) §5.5) |
| **Superseded by** | — |

---

## 1. Context

[ADR-345](ADR-345-mcp-makes-forms-web-maps-and-dashboards.md) gave an MCP client three tools that *make* an item, and
[ADR-346](ADR-346-an-assistant-inside-studio.md) put the same tools inside Studio, where the assistant asks its user to
approve each edit-tier call. Nothing changed an item that already existed. A person who says *"hide the paths layer on
the trees map"*, *"add a question about the tree's age to the survey"* or *"put a count of trees on the operations
dashboard"* got an explanation, or a second copy of the item with the change in it and the first one left in place.

Changing something that exists is a different act from making something. A new item can be deleted and nothing else was
touched; a changed item has lost what it was. An assistant that asks its user to approve a call is asking about a call
whose effect the user cannot see in advance, and the person who approves it will, sooner or later, want it back. The tools
therefore carry their own way back (§5.2), not a promise that the model will remember what was there.

## 2. Alternatives considered

### Alternative A — one tool, `update_item`, with a type and a JSON body

ArcGIS's item `update` as a tool: the model sends `text` for a web map, a form or a dashboard. It is general, and it is
wrong for the same reasons ADR-345 gave Alternative A: a form saved through the item's `update` skips
`FormDefinition.Check`, a model must produce a whole document to change one layer's opacity, and it will, sometimes,
drop the rest of it. Refused. The portal's `update` is kept for what it is good at — the details of an item (§5.1).

### Alternative B — operations only; the model never sends a whole document

Each tool takes operations (add a layer, remove a question) and nothing else. Predictable, and it leaves the model with no
way to do what the operations do not name — a renderer written by hand in a shape the tool has no argument for, a form
rewritten wholesale. Refused as the only path. Kept as the default, with the whole document or model as the one escape
(§5.3) — the same shape as ADR-345's `layers` and `document`.

### Alternative C — no undo; the assistant reads the item before it changes it

The assistant, not the tool, would keep the *before*. That works for the assistant and for nobody else: an external MCP
client gets the same tools, and the browser's copy of an item is gone when the page is. Refused: the cheapest place to keep
the old value is the tool that has just read it, as the caller, to make the change.

### Alternative D — chosen: a tool per kind of item, each the call Studio makes, each returning the `before` that restores it

Four tools, each reading the item as the caller, changing what it was told to change and saving by the route Studio's own
screen saves by. Each answers with `before`. The server's checks — who may change the item, what a form must contain, how
big a document may be — are those of the routes, and a refusal is passed on in the route's words.

## 3. Counterarguments to the preferred option

- **The tools change what people made, and a model chooses what to change.** True, and the reason they are in the
  assistant's *confirm* mode set the same as every other edit-tier tool (ADR-346 §5.5): the user sees the call and
  approves it. Direct mode is the organization's choice and was already made for the tools that delete features.
- **`before` can be large.** A web map's document may be some hundreds of kilobytes. It is returned whole because an
  undo that restores *most* of a document is not an undo. Documents are capped by their routes (a web map by
  `WebMaps.MaximumDocumentBytes`), and the assistant cuts a result at `McpServer.TextCeiling`; a `before` cut there cannot
  be sent back, which the assistant must be told (condition 2).
- **An undo made after somebody else changed the item overwrites their change.** True, as Studio's own Save does. The
  tools do not lock and do not compare versions; the routes have no version to compare. Said in the tool descriptions so
  the model says it.
- **A form that is published is changed on paper only.** Studio's designer saves such a form as a draft and the form
  people fill in does not change until it is published again (ADR-287 §5.13). This tool does the same and **says so**
  (`republish`) instead of publishing for the model: publishing writes to the layer's schema and needs a privilege of
  its own.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Each tool changes what it is told to and sends back what restores it | Change, send `before` back as the arguments, compare with the original, for all four tools, including a tag list cleared on a web map and a form's choice lists | `McpUpdateToolsTests` |
| The web map is saved as Studio saves it: its title, summary and sharing are kept | The `PUT /content/webmaps/{id}` body is checked for all three | `McpUpdateToolsTests` |
| Bad arguments change nothing | Every refused call is followed by the check that no save was made | `McpUpdateToolsTests` |
| The server accepts these calls as the caller and refuses a caller who may not change the item | A fixture run | `McpChangesItemsThroughTheServerTests` (condition 1) |

## 5. Decision

### 5.1 `update_item`

`POST /sharing/rest/content/users/{owner}/items/{id}/update`, the portal's own `update`, addressed by the item's owner as
every other portal item write here is. Arguments: `id`, and any of `title`, `snippet`, `description`, `tags` (a list that
**replaces** the item's tags), `accessInformation` and `licenseInfo`. Only what is sent is changed, and an empty string
clears a text. It works on whatever the portal's `update` works on — a service, a web map, a file, a form, a dashboard —
and on each of them keeps what the route keeps: a service keeps one text for its snippet and its description, and
credits are a service's; a field the item does not keep is **refused and nothing is changed**, in the route's words.
A web map's empty tag list is its own call (`PUT /content/webmaps/{id}/tags`), because the portal's `update` ignores an
empty `tags` for a web map. The answer reads the item again, so `changed` lists what the server kept and not what was
asked.

The owner-or-administrator rule is the route's (`Manages` in `PortalEndpoints.ItemWrites`, which answers 403 *"is not yours
to change"*); the tool makes no check of its own.

### 5.2 The undo contract

Every tool of this ADR answers with a `before` object that **sent back to the same tool as its arguments puts the item as
it was**:

| Tool | `before` | Restores by |
|---|---|---|
| `update_item` | `{id, <each field that was sent, with its old value>, tags?}` | the same call; an old value that was empty is sent as an empty string and clears the field |
| `update_web_map` | `{id, document}` — the whole document as it was | `update_web_map` with `document` |
| `update_form` | `{id, model}` — the whole XLSForm model as it was | `update_form` with `model` |
| `update_dashboard` | `{id, document}` — the whole dashboard as it was | `update_dashboard` with `document` |

*(Used 2026-12-12 by [ADR-348](ADR-348-the-assistant-in-every-place.md) §5.5: the assistant's Undo is `POST
/content/assistant/undo`, which sends a step's `before` back to the same tool, and for a tool that made an item, moves
that item to the recycle bin.)*

"Exactly" means *equal as JSON* (the stores hold documents as `jsonb`, which does not keep the order of an object's keys)
and, for a form, equal as a model (`FormModel.SameAs`). Not restored, because the tools never touched them: sharing, the
owner, the item's picture, and — for a form — whether it is published. A restore is itself a change and returns its own
`before`, so an undo can be undone.

### 5.3 `update_web_map`

Reads the map as Studio's map screen opens it (`GET /content/webmaps/{id}`) and saves as it saves
(`PUT /content/webmaps/{id}` with the title, summary and sharing it read, so none of them changes). Operations, applied
in this order, and in one save:

- `addLayers` — services named as `create_web_map` names them (`folder/name`, or `folder/name/{layer id}`), added **on top**
  with the pop-up from their fields, the first named at the top. At most 25 in one call.
- `layer` (an id in the document, or a title; two layers of one title is refused and the ids are named) with one or more of
  `remove`, `position` (`top`, `bottom`, `up`, `down`, or a number from the top), `visible`, `opacity` (0–1), `layerTitle`,
  `filter`, `renderer`, `popupInfo`, `labelingInfo`. A filter is tried against the layer first, as Studio's filter box
  tries one (`returnCountOnly`), and refused if the layer refuses it. A renderer is `simple`, `uniqueValue` or
  `classBreaks`, and is checked for what each needs to draw; it is written to `layerDefinition.drawingInfo.renderer`, and
  labels to `drawingInfo.labelingInfo` with `showLabels`, as the Map screen writes them.
- `basemap` — `osm` or `none`.
- `document` — the whole web map, **alone**.

A call with none of these, with a `layer` and nothing to do to it, or with a `document` and anything else, is refused
before anything is read. Group layers are not entered: a layer inside one is changed by `document`.

### 5.4 `update_form`

Reads the form as the designer opens it (`GET /admin/forms/{id}`) and saves as it saves
(`PUT /admin/forms/{id}/model`), so the check an upload gets is the check a change gets and a refusal comes back with its
sheet, row and column. `addQuestions` (the shape of `create_form`'s `questions`, after `after` or at the end; a select
question's choices go to a list of its own in the choices sheet), `removeQuestions` (by name; a choice list nothing else
uses goes with it; a group is refused, since removing one row would leave its end), `changeQuestions` (`label`, `required`,
`hint`, `choices` — which replaces the question's list in place and names the other questions that share it), or `model`
alone.

**Publishing is not done.** The answer says whether the form is published (`published`), whether the saved form now differs
from the published one (`changedSincePublished`), and, when it does, that the form people fill in is unchanged until it is
published again from its page in Studio (`republish`).

### 5.5 `update_dashboard`

*(Amended 2026-12-16 by [ADR-358](ADR-358-the-assistant-builds-a-whole-dashboard.md): thirteen kinds rather than five, a layout in rows when no `nextTo` is named, selectors wired to what reads their layer, a group field chosen only when it is mostly filled, and `create_dashboard` takes the same `widgets`.)*

Reads the item (it must be a `Dashboard`) and its data as the dashboard page does, and saves through the item's own `update`
with the document as `text`, as the designer saves (`dashboard-designer.js` `save`). `addWidgets` — `indicator`, `list`,
`chart` (`bar` or `pie`), `map` and `details` — each written in the shapes the designer writes (`template`, `setSource`):
the dataset on the layer's item, a count of the object id or the statistic and field named, a chart grouped by `groupBy` or
the layer's first text field, a pie's slices coloured from the values the layer reports, a list of the `fields` named, a map
of the web map `mapItemId` — and placed in the layout beside `nextTo` on a `side`, or at the end. `removeWidgets` by id,
as the designer removes (the layout closes over the gap, and actions that targeted the widget are dropped). `document`
alone. A widget with no `layer` is added without data and the answer says so (`notes`), as the designer's *Add* does.

The tool adds the five kinds ADR-345's owner request named; the others the designer makes (gauge, table, selectors, rich
text, embedded content, legend) are the designer's, or `document`'s.

### 5.6 Tier, annotations and who sees them

All four are in the **edit** tier, annotated not read-only, not destructive, and idempotent only for `update_item`.
They are listed to any signed-in caller (`Offered` is a courtesy, not a check — ADR-341 §3): changing an item is decided
by the route, by ownership, and a member who owns nothing gets the route's refusal. The audit row each route writes
(`webmap.update`, `form.save`, `service.update`, `document.update`) carries the caller and `transport: mcp`.

### 5.7 INFERRED — for the owner to confirm

- **(a)** The tools are in the **edit** tier, not administration — as ADR-345 §5.5 (a) put making an item there: they change
  what the caller owns (or an administrator may change), and sharing, ownership and deletion stay in administration.
- **(b)** `update_item` does not change sharing, owner or protection, and `update_web_map` does not change the item's title
  or summary: those are `share_item`'s and `update_item`'s.
- **(c)** The undo is the tool's own `before`, whole, not a delta. The size is paid for the guarantee.
- **(d)** The basemap is `osm` or `none` by name; any other basemap is `document`'s.
- **(e)** A dashboard's widgets are added at the end of the root layout unless `nextTo` is given, which differs from nothing
  the designer does, but differs from what a person would choose by eye; a model is expected to use `nextTo`.
- **(f)** A removed form question's choice list is removed with it when no other question uses it, so that an upload of the
  saved form does not carry a list nothing refers to.

## 6. Consequences

- An AI client, and the assistant, can change what exists as well as make it, and can put it back.
- `before` is part of the tools' public shape from now on; a change that stops a `before` restoring an item is a breaking
  change to the tools.
- The assistant's *Undo* can be a call of the tool it undoes, with nothing kept but the answer it already has.
- `create_web_map` now shares its layer-reading code with `update_web_map` (`OperationalLayersAsync`); `create_web_map`'s
  behaviour is unchanged and its tests are the check.
- **State.** None of its own. The previous document is carried in the answer, not stored.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | An item that a tool changes is not changed by somebody else between the tool's read and its save, and not between the change and its undo | Not guaranteed; stated in the tool descriptions. The routes do not version |
| — | A model uses `nextTo`, and `fields` and `groupBy`, when it knows the dashboard's layout and the layer's fields | Unmeasured; condition 3 |

## 8. Dependencies

ADR-345 (the create tools, whose helpers these share), ADR-346 (the assistant that approves the calls and offers *Undo*),
ADR-341 and ADR-344 (MCP), ADR-079 (web maps), ADR-287 (forms and draft-versus-published), ADR-320 (dashboards).

## 9. Revisit triggers

- Two people changing one item through the assistant and one's undo erasing the other's change, in a report: then the tools
  compare the item's modified time before they save and refuse when it moved.
- A `before` cut by the assistant's result ceiling, in practice: then the assistant keeps the `before` itself, or the tools
  return a handle to it.
- A model that needs to change a group layer's child, a gauge or a table: then the operations grow, as ADR-345's did.

## 10. Dissent

None recorded.

## Conditions

1. **The fixture run.** `McpChangesItemsThroughTheServerTests` — each tool against a running server as the item's owner,
   change then restore, each item read back through Studio's own route — has to pass, and a member who does not own the item
   has to be refused. **PARTLY DISCHARGED 2026-12-12:** the owner's half passed on a local PostGIS fixture (a web map's
   details and layer, a form's question, a dashboard's widget, each put back by its `before` and read back equal). The
   fixture has one member, so the refusal of a second member is not exercised end to end; it is the route's
   (`PortalEndpoints.ItemWrites` `Manages`, `ManagedMapAsync`, `ManagedFormAsync`), which have their own tests.
   **DISCHARGED 2026-12-26** on dev.graticula.com: a second, temporary member was refused by `update_item`,
   `update_web_map`, `update_form` and `update_dashboard` on the first member's items — *"… is not yours to change"* —
   also while the items were shared with the organization (they were unshared afterwards), and the administrator
   changed and deleted the same member's item through the tools. The run found a fault, fixed in the same change: the
   tools built the item's write route from the owner the item document showed, and Q-127 shows the owner as
   `graticula` to anyone but the owner, so a non-owner was answered *"User does not exist"* and an administrator would
   have been refused the same way. They now write through the caller's own address when the shown owner is the
   product's name (`McpCatalog.WritesAs`), and the route decides; `McpProtocolTests` covers it.
2. **The assistant's Undo and the result ceiling.** The in-app assistant's *Undo* sends a tool's `before` back, and a result
   longer than `McpServer.TextCeiling` is cut: a web map with a large document has to be changed and undone through the
   assistant, and the cut has to be seen to be safe (the assistant must say that it cannot undo, rather than send half a
   document). **DISCHARGED 2026-12-26** on dev.graticula.com with a real model (`claude-haiku-5-5`): a web map *zz big
   map 1226* with a pop-up description of 121,000 characters was changed through the assistant (a layer's opacity to
   0.5). The tool's result was over the ceiling and was cut, and *Undo* refused with the cut message instead of sending
   anything; the document read back whole (121,637 characters, opacity 0.5). The refusal now also says how to change it
   back (`AssistantUndo`). That `before` is sent back when it is whole was seen the same night, when a rename was
   undone and the old title read back from the server.
3. **A dashboard these tools changed, opened.** A dashboard with each of the five widgets added through `update_dashboard`
   opened in Studio's designer and runtime, and in ArcGIS Dashboards (ADR-320 condition 3). **DISCHARGED 2026-12-26**
   with ADR-358 condition 3, which it shares an item with: the real model made an empty dashboard and added one widget
   of each of the fourteen types through `update_dashboard`. It drew whole in Studio's runtime and designer on dev, and
   in ArcGIS Dashboards on a production ArcGIS Enterprise portal; the record and the four faults it found are there.
4. **A published form changed.** A published form changed through `update_form`, read back as a draft with
   `changedSincePublished`, and published again from Studio. **DISCHARGED 2026-12-26** on dev.graticula.com: a
   question *remarks* added by `update_form` to the published *zz asst check 1226* came back with
   `changedSincePublished: true`; the live form and its layer were unchanged until *Publish again* in Studio, after
   which both had *remarks*. The run found that Studio's designer, opened by *Publish again…*, landed at the top of the
   page with the plan out of sight; it now scrolls to the plan (`console.js`, `formPublishOnOpen`).
