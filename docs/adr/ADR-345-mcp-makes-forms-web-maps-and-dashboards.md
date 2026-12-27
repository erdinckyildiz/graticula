# ADR-345 — MCP makes forms, web maps and dashboards

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` that each tool is the REST call Studio's own screen makes, as the caller · `MEDIUM` for the defaults of §5.5 (INFERRED) |
| **Decided** | 2026-12-12 |
| **Supersedes** | — (extends [ADR-341](ADR-341-an-ai-client-reaches-graticula-over-mcp.md) §5.5 and [ADR-344](ADR-344-mcp-catalogs-and-the-gis-tools-behind-them.md) §5.1) |
| **Superseded by** | — |

---

> *(Extended 2026-12-12 by [ADR-347](ADR-347-mcp-changes-existing-items.md): `update_item`, `update_web_map`, `update_form` and `update_dashboard` change an item that exists, by the same routes, and answer with the `before` that restores it. §5.5 (c) — that a dashboard is made empty — is unchanged; `update_dashboard` adds widgets afterwards.)*

## 1. Context

The owner asked whether an AI client connected to Graticula could *make* things: *"claude bağladığımız graticula
hesabından claude'a iş yaptırmak. mesela yazı kullanarak uygulama içerisinde form ürettirmek gibi."* It could not. MCP's
tools read, query, edit features, run tasks, publish a table and manage members, and none of them makes an item. A
person who says *"make a field form for the trees layer"* gets an explanation instead of a form.

Asked which items, the owner chose all three that Studio makes from a layer — forms, web maps and dashboards — over
forms alone (2026-12-12). They also asked for the same thing **inside** Graticula, without leaving it, from Claude and
from ChatGPT; that is a later ADR. It uses these same tools in process, which is why they come first. *(That ADR is
[ADR-346](ADR-346-an-assistant-inside-studio.md), 2026-12-12: Studio's assistant runs these tools in process for the
signed-in member, with the organization's own Anthropic or OpenAI key.)*

## 2. Alternatives considered

### Alternative A — one tool, `add_item`, with a type and a JSON body

ArcGIS's `addItem` as a tool. It is general, and it is wrong for the two of the three that matter most. A form added
through `addItem` skips `FormDefinition.Check` (the portal's app-item path checks only that the text is JSON), so a model
could make a form that refuses its first answer. A model would have to write a whole web map with pop-ups to get a
usable one. Refused: the tool would be a thin pipe, and the work — fields to questions, fields to pop-ups — would be
left to the model, which does it worse than code that reads the layer.

### Alternative B — make the items from layers only

Each tool takes a layer and builds the item from its fields; nothing else. Predictable, and it cannot make the form a
person describes in a sentence (*"ask for the species, the height, and whether it is healthy"*), which is the case the
owner named. Refused as the only path; kept as the default path (§5.2).

### Alternative C — chosen: a tool per item, each the call Studio makes, from a layer or from what the model writes

`create_form` posts to `/admin/forms` (the route Studio's *Upload* and designer use, which checks the form);
`create_web_map` posts to `/content/webmaps` (Studio's map save); `create_dashboard` posts to `addItem` with type
`Dashboard` (Studio's *New item › Dashboard*). Each builds the item from a named layer by default, and takes the model's
own questions or document instead when given.

## 3. Counterarguments to the preferred option

- **A model can now make clutter.** Every call is a new item. Each is private to its maker, counts against nothing, and
  is deleted like any item; the audit row (`transport: mcp`) says which client made it. A quota is not added for a
  problem nobody has measured.
- **A dashboard document from a model is not checked.** True, and true of Studio's `addItem` path today. The designer
  opens whatever is stored, and ArcGIS Dashboards' own format is the contract (ADR-320). The default is the empty
  dashboard, which is known to open.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The three tools make what Studio's screens make | A form from `hosted/ci_buildings` layer 0, published to it; a web map over it with pop-ups; an empty dashboard — each read back through Studio's route and deleted | `McpMakesItemsThroughTheServerTests` (fixture, 2026-12-12) |
| Fields become the right questions | OID, GlobalID and editor tracking left out silently; a blob said in `leftOut`; a coded-value domain a `select_one` with its list; not-nullable required | `McpCreateToolsTests` |
| A member who cannot create content is not offered them | `tools/list` for a viewer | `McpCreateToolsTests` |

## 5. Decision

### 5.1 Three tools, in the edit tier

`create_form`, `create_web_map` and `create_dashboard`, each listed to a member holding `ContentCreate`. Each makes its
item **private to its maker**; sharing it is `share_item`'s (administration tier), as in Studio, where making and sharing
are two steps. Each answer gives the item's id and its page in Studio.

### 5.2 A form from a layer

Named a hosted layer, `create_form` reads it as the caller and writes one question per field a person fills in, in the
layer's order: text, integer, decimal, `dateTime` (a date field) or `date` (a date-only field); a coded-value domain
becomes `select_one` with its codes as choices; a field that may not be null is required. A location question
(`geopoint`, `geotrace` or `geoshape`) comes first for a layer with geometry. Left out: the object id, the GlobalID and
the editor-tracking fields (the layer fills those), fields the layer marks not editable, and fields of a type no question
writes (a blob, a raster, XML), which are named in `leftOut`. Its settings sheet names the layer in `submission_url`, so
it writes to that layer and adds nothing to it (ADR-287 §5.17).

With `questions` the model writes the form itself — type, name, label, required, hint, choices — and with `model` the
whole XLSForm. Either way the server checks it as it checks an uploaded workbook, and a refusal comes back with its sheet,
row and column.

`publish: true` publishes it at once (`POST /admin/forms/{id}/publish`, which needs `ContentPublishFeatures`); a refusal
there leaves the form made and says why under `publishing`.

### 5.3 A web map from layers

`layers` names services (`folder/name`, every layer) or layers (`folder/name/3`), top first. Each becomes a feature layer
with its absolute address on this server, and a pop-up from its fields as Studio's map writes one on save (Field Maps
refuses a layer without one). The basemap is OpenStreetMap, as Studio's new map. Or `document` is the whole web map.

### 5.4 A dashboard

The empty dashboard Studio's designer saves first, with the title in its header — to be laid out in the designer — or
the `document` given.

### 5.5 INFERRED — for the owner to confirm

- **(a)** The three tools are in the **edit** tier, not administration: making a private item changes nothing anybody
  else sees, as editing a feature does not; publishing a table, which serves data, stays in administration.
- **(b)** A form made from a layer has at most 100 questions, and a map at most 25 layers.
- **(c)** A dashboard made without a `document` is empty: widgets are laid out in the designer. Building widgets from
  a layer is left to the model's `document`, or to the in-app assistant's later ADR.
- **(d)** A form is not published unless asked; publishing writes nothing to the layer, but it is a second privilege.

## 6. Consequences

- An AI client can make the three items Studio makes from a layer, as the person who connected.
- The in-app assistant the owner asked for next can use these tools in process, unchanged.
- The tool context now carries the server's origin as the caller reached it (`McpScope.Origin`), because a form and a
  map name their layer by absolute address. Where there is no request, a tool that needs it says so.
- **State.** None of its own: each item is stored as Studio's would be (a form document, a web map, a dashboard item, in
  the catalogue, shared across nodes); the tools hold nothing between calls.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | A model given a layer's description writes usable questions when asked to write them itself | Unmeasured; condition 1 |

## 8. Dependencies

ADR-287 (forms, §5.17 existing layer), ADR-079 and ADR-110 (web maps and pop-ups), ADR-320 (dashboards), ADR-341 and
ADR-344 (MCP).

## 9. Revisit triggers

- A model's dashboards that do not open in the designer: then `create_dashboard` builds widgets itself rather than
  taking them.
- Items made over MCP that nobody opens again, in numbers: then a quota.

## 10. Dissent

None recorded.

## Conditions

1. **A form made from a sentence through a real client.** In claude.ai (or Claude Desktop), ask for a form for a hosted
   layer in words, open it in Studio and submit one answer through its web form. **DISCHARGED 2026-12-27**: Claude Desktop
   19.39161 (Opus 5.6), with the stdio program in its `claude_desktop_config.json`, was asked in one sentence for a form over
   a hosted point layer on the dev server. It read the layer, made the form with four questions and a location, and said
   what it had made and that it was a draft. The form was published from Studio, an empty submission was refused for the
   required question, and one answer sent from the web form was read back from the layer with its point. It signed in as a
   publisher made for the test, not as an administrator. **Found:** Studio's confirmation said publishing would make a new
   service, while it writes to the layer the form names; it now shows that layer (ADR-287 §5.17).
2. **The same through ChatGPT.** The owner has a ChatGPT account: connect it to this server's `/mcp` as a connector and
   make one item. **DISCHARGED 2026-12-27**, in two runs. First the agent inside ChatGPT's desktop app (`codex` 0.180, GPT-6.2 Sol, signed
   in with the ChatGPT account), run as its own process with the stdio program configured, made and published a form over
   the same layer, and an answer sent from its web form reached the layer. Its first `create_form` was refused and its second
   succeeded. **Found:** this client speaks 2026-07-28, and the stdio program sent none of
   the headers that revision needs, so the server refused every message; fixed the same day (ADR-341 condition 2).
   Then the app's own window, started again: in its Codex mode, which runs on the computer, it made and published the form
   in 17 seconds over the stdio program, and in 19 seconds over `/mcp` itself, signed in through OAuth as the test member. Its
   ChatGPT mode runs in OpenAI's cloud and sees no server set up on the computer; chatgpt.com's own connector was not
   added to the owner's account. **Found, and fixed the same day:** (a) the refused first call: `questions` was declared an
   array without saying of what, the client took it for strings, and twelve arguments of nine tools carried the same gap;
   each now has the shape of one element, and a test refuses an array without it; (b) a connector signed in through OAuth
   was offered the form tools and refused by their address, and was offered sharing and deleting and could use them (ADR-342 §5.5);
   (c) the sign-in page did not say that a connector can make and change items.
