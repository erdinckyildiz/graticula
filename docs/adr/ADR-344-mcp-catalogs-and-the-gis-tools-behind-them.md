# ADR-344 — MCP grows maps, places, routes and geoprocessing, offered through catalogs, in every organisation

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` that each new tool is an existing REST call made as the caller · `MEDIUM` for the defaults of §5.8 (INFERRED) · `MEDIUM` for D-642's repair until it is measured with the built-in apps in a second organisation (condition 5) |
| **Decided** | 2026-12-11 |
| **Supersedes** | — (extends [ADR-341](ADR-341-an-ai-client-reaches-graticula-over-mcp.md) §5.5 and [ADR-342](ADR-342-a-remote-mcp-connector-signs-a-member-in-through-oauth.md)) |
| **Superseded by** | — |

---

## 1. Context

The owner asked how ArcGIS Enterprise 12.2 offers MCP and whether Graticula can have a similar structure. Asked to
choose, they answered *"Hepsi, sırayla"* (all of it, in order), and then added *"multi tenant bir yapıda nasıl
kullanılır?"*, so this decision also covers how MCP behaves in a deployment of several organisations
([ADR-204](ADR-204-one-deployment-holds-several-organisations.md)).

What 12.2 has was read from Esri's public documentation, not recalled. The pages were *Introduction to MCP for ArcGIS
Enterprise*, *Default MCP tools*, *MCP catalogs*, *Manage MCP catalogs*, *Select an authentication technique*,
*Connect from MCP clients*, *Enable MCP*, *Extend*, *Expose a web tool as a custom MCP tool* and *Install*, all under
<https://doc.esri.com/en/mcp-arcgis-enterprise/latest/>, together with the *ArcGIS Enterprise MCP API Reference*.
Behaviour was read; no implementation was.

- **Eleven built-in tools:** search content, describe an item, describe a layer, query, get a map image, find address
  candidates, reverse geocode, solve a route, get a geoprocessing task's definition, and get a geoprocessing job's
  status, plus one help tool for search syntax. There is no edit or administration tool.
- **Catalogs.** An administrator makes an *MCP Catalog* item, chooses its tools, and shares it like any item. Each
  catalog has its own endpoint (`…/mcp/<item id>`), and the default catalog is `…/mcp/default`. Sharing a catalog grants
  no access to what its tools reach.
- **Custom tools.** A geoprocessing web tool tagged `mcp` becomes a tool, with no code; the default catalog takes at
  most 20 of these. A Java `IMCPTool` packaged as a `.mcp` file also becomes a tool, at most 50.
- **Packaging and transport.** MCP is a separate component installed on every hosting-server machine. It speaks
  Streamable HTTP only, at revision 2025-06-18, and is turned on by an *External AI client access* setting.
- **Authentication.** An API key, a portal token, or OAuth configured by hand per client. Dynamic registration is not
  supported.

Graticula 2.0.2 already has search, item, service description, query, three edit tools and thirteen administration
tools (ADR-341). It has OAuth sign-in for connectors, with dynamic registration and metadata documents (ADR-342), and
a stdio bridge. What it lacks is maps, places, routes and geoprocessing through MCP, tools an administrator adds
without code, and catalogs. The server already has every one of those operations as REST: `MapServer/export`,
`Utilities/Geocode/GeocodeServer`, `Network/{name}/NAServer`, the analysis `GPServer`s ([ADR-222](ADR-222-geoprocessing-is-built-in-analysis-tools.md)) and members' toolboxes
([ADR-223](ADR-223-user-tools-run-sandboxed-on-grapy.md)).

## 2. Alternatives considered

1. **Use Esri's tool names** (`query_data`, `get_map_image` …). Rejected. A client discovers tools by listing them, and
   nothing calls an MCP tool by a name it was not told. Renaming the eight tools that already exist would break every
   prompt and configuration written since v2.0.0.
2. **A plug-in API for coded tools, like `IMCPTool`.** Rejected for now. Members' toolboxes already run their own code, in
   Python, behind grapy's fence (ADR-223), and a toolbox tagged `mcp` becomes a tool. A second extension
   mechanism, in-process and in .NET, would be a second place for somebody else's code to run inside the server, which
   is exactly what ADR-223 fenced away.
3. **Catalogs as a server setting**, a list of named tool sets. Rejected. An item is shared, searched, owned and deleted
   the way everything else in the portal is. It is per organisation by construction (the row-level floor of ADR-204),
   and it is what an ArcGIS administrator expects.
4. **Chosen:** new tools over existing REST, a toolbox tagged `mcp` as a tool, and catalogs as items, each step built on
   the one before it.

## 3. Counterarguments to the preferred option

- **A toolbox that runs as a tool is code run on a model's say-so.** It runs only as the member, with the member's
  privileges, inside grapy's fence, and only where an administrator turned the edit tier on. It is also audited like
  any other edit.
- **More tools make a longer list for the model to choose from.** That is what catalogs are for: a catalog of five
  tools for one task.

## 4. Evidence

- In-process calls carry the outer request's `Host`, so a tool's REST call is routed to the caller's own organisation
  (`InProcessRest`, the header list). This was never tested in a deployment of several organisations; condition 4 tests
  it.
- ~~`/admin/settings/mcp` is on the tenant administrator's allowlist (`Tenancy.cs`), and `server_setting` carries the
  tenant floor (ADR-204 §5b). Each organisation therefore has its own switch.~~ Wrong: the floor does not reach a setting the store keeps under one name for the deployment. See §5.4.1.
- `oauth_app.client_id` is the table's primary key, and `oauth_code` and the refresh table reference it. With metadata
  documents, claude.ai's client id is the same URL in every organisation. The first organisation to see it owns the row,
  and in any other organisation the row is hidden by the floor while its key is still taken. A second organisation's
  members could therefore not sign in with claude.ai at all. This is [D-642](../architecture-debt.md), which had been
  recorded as a curiosity and is in fact a defect for every multi-organisation deployment.

## 5. Decision

### 5.1 Step 1: new tools, each one REST call or a few

*(Extended 2026-12-12 by [ADR-345](ADR-345-mcp-makes-forms-web-maps-and-dashboards.md): three tools that make an item, each the REST call Studio makes.)*

*(And 2026-12-12 by [ADR-347](ADR-347-mcp-changes-existing-items.md): four tools that change an item that exists, each answering with the `before` that restores it.)*

*(And 2026-12-12 by [ADR-346](ADR-346-an-assistant-inside-studio.md): Studio's assistant offers these tools, every one of the read and edit tiers, with no catalog of its own.)*

| Tool | Tier | REST |
|---|---|---|
| `export_map` | read | `MapServer/export` of a map service. The PNG is returned as MCP image content, beside a text block giving the extent. |
| `find_address` | read | `findAddressCandidates` on the organisation's geocoder (`Utilities/Geocode/GeocodeServer`), or on a named locator. |
| `reverse_geocode` | read | `reverseGeocode` on the same geocoder. |
| `solve_route` | read | `NAServer/Route/solve` of a network service, by stops. |
| `describe_gp_task` | read | A geoprocessing task's parameters: the analysis services, or a member's toolbox. |
| `run_gp_task` | edit | `execute` for a synchronous task, or `submitJob` for an asynchronous one. |
| `gp_job_status` | read | `jobs/{id}`, with its results once it has finished. |

`run_gp_task` is in the edit tier because a toolbox may write. A model that can only read cannot start one.

### 5.2 Step 2: a toolbox tagged `mcp` is a tool

- Each task of a toolbox item that the caller can see and that carries the tag `mcp` is listed as its own tool, named
  `<toolbox>__<task>`, lower-cased, with anything outside `[a-z0-9_]` turned into `_`.
- Its input schema comes from the task's own parameter list. It is in the edit tier.
- At most 50 are listed per caller, most recently published first, as Esri caps its own list. *(Amended 2026-12-11: this
  said "modified"; an item here keeps no modification time, so the order is by publication.)*
- Removing the tag removes the tool on the next listing. There is no cache to wait for, because the listing is read as
  the caller.

**How it was built (2026-12-11).** A toolbox is not a portal-search item here: it has its own page and its own
`/content/toolboxes` routes (ADR-223). So the tag is set there: `PUT /content/toolboxes/{name}/tags`, its owner's or an
administrator's as sharing is, writes the item's `tags`, and the toolbox page has an *Offer its tools to AI clients* box
that sets or clears `mcp`. `tools/list` reads `GET /content/toolboxes` as the caller, the same call the toolbox page
makes, which answers only the toolboxes the caller may run. A toolbox tool is `run_gp_task` against `Tools/{toolbox}`
with the tool's arguments as the task's parameters, so it is refused, fenced, audited and filed as that tool is. A
call names the tool, and the tool is looked up again as the caller, so a tool the caller can no longer see is unknown.
The listing is read only when the edit tier is on and the caller is signed in, because neither can run one otherwise.

### 5.3 Step 3: catalogs

- An item of type `MCP Catalog`. Its data is `{ "tools": [names…] }`. It is created and edited in Studio (Content › New
  item) and through `addItem` and `updateItem`.
- Its endpoint is `/mcp/{item id}`. A caller who cannot see the item gets 404, as for any item. The tools offered are
  the catalog's tools within the tiers the organisation turned on, so a catalog never offers more than `/mcp` would.
- Sharing a catalog grants nothing behind it. Every tool is still a REST call made as the caller.
- `/mcp` stays what it is: the default catalog, which is every tool in the tiers turned on.
- OAuth's protected-resource metadata (ADR-342) is answered for `/mcp/{id}` as for `/mcp`. The resource is the
  catalog's own URL. ~~A token bound to one catalog's URL does not open another.~~ *(Amended 2026-12-11, (n) below: a
  token asked for `/mcp` or for any catalog opens all of them.)*

**How it was built (2026-12-11).** The type is a fourth kind of ADR-264's app items, `mcpcatalog`, so `addItem`,
`updateItem`, search, sharing, the recycle bin and the item page take it as they take a dashboard. `POST /mcp/{id}` reads
the item and its data through the portal's own routes as the caller, so a catalog that is absent, not a catalog, or not
shared with the caller is one 404 with one sentence. Its names narrow `tools/list` and `tools/call`; a toolbox's tool is
carried by its `<toolbox>__<task>` name, and the toolboxes are read only when the catalog names one. Studio's form is
New item › *MCP catalog*: a title and the tools this member is offered now (`GET /content/mcp/tools`), by tier; the item
page shows the address with Copy and the tools with *Edit tools*. Names the editor is not offered are kept on save.

**Made like ArcGIS Enterprise's — owner decision 2026-12-12**, asked with the four differences that Esri's *MCP server
for ArcGIS Enterprise* documentation showed against ours: *"Dördünü de ArcGIS gibi yap"*.

1. The form has ArcGIS's two sections and its button: **Catalog details** (a name of at most 50 characters and a
   description of at most 1,024, which is stored as the item's summary) and **Catalog components** (the tools), then
   **Create MCP catalog**. The item page shows **Details** with the **URL**, and **Catalog components** with **Edit**.
2. **Every catalog includes three tools whatever it names**, and two more once it carries a task — ArcGIS's Describe
   Item, Search Portal Content and Describe Layer, and Get GP Task Definition and Get GP Task Job Status, which it adds with
   a web tool. Which of ours they are is (o) below. The server adds them (`McpScope.Always`, `McpScope.WithTasks`), so a
   catalog made through `addItem` gets them too; `GET /content/mcp/tools` names them, and the form shows them ticked and
   locked. The names are not stored in the item's data.
3. **`/mcp/default`** is `/mcp` under ArcGIS's address for the default catalog, which in ArcGIS is not an item either.
   Its protected-resource metadata is answered and its URL is a resource a token may be asked for, as a catalog's
   is — (p).

### 5.4 Step 4: several organisations

1. Each organisation has its own switch, its own catalogs and its own `mcp`-tagged toolboxes (both are
   items, so the floor keeps them apart). **"Its own switch" was written here as already true, and it was not:** `/admin/settings/mcp` was on the tenant administrator's allowlist while `PostgresServerSettingStore` kept `mcp` once for the deployment, so one organisation turning the edit tier off turned it off for all. The two-organisation test found it; `locator_order` had the same fault. Both are now organisational, and `AnOrganisationsSettingIsKeptPerOrganisationTests` holds the allowlist and the store's list together. The claim had been read off the allowlist without looking at where the value is stored ([D-46](../architecture-debt.md) instance 24).
2. A tool call is answered in the caller's own organisation, because it is routed by the same host as the request that
   made it. A member of another organisation is an outsider there, as at every other endpoint.
3. **D-642 is repaired — owner decision 2026-12-11**, asked because it reverses ADR-342 §5.10 (e), which they had confirmed that morning: *"Evet, her kuruluş bağlansın"*. Asked first how members connect their own clients, they were told that inside one organisation every member already signs in as themselves, and that this is about a deployment of several: `client_id` becomes unique per organisation, so claude.ai's metadata URL can be a client in
   each one. The built-in apps (Pro, the Python API, Field Maps), which every organisation reads through the policy of
   migration 115, must keep working in every organisation; condition 5 measures that.

### 5.5–5.7 Unchanged

The audit (`transport: mcp`), the anonymous read tier, the no-session transport and the stdio bridge all apply to every
new tool and to every catalog endpoint.

### 5.8 INFERRED — for the owner to confirm

- **(a)** Our own tool names, not Esri's (§2.1).
- **(b)** `run_gp_task` and toolbox tools are in the edit tier. Maps, places, routes, task descriptions and job status
  are in the read tier.
- **(c)** `export_map` is at most 2048 pixels a side, 800×600 by default, and PNG only.
- **(d)** `solve_route` uses the first network service the caller can see when none is named.
- **(e)** At most 50 `mcp`-tagged toolbox tools per listing.
- **(f)** A catalog lists tools by name, and a name that no longer exists is ignored, not refused.
- **(h)** `export_map` takes `width` and `height` (800×600 by default, 16–2048), `bboxSR` 4326 by default, `layers` as `"0,2"`, opaque by default. A picture over the in-process ceiling of 4 MiB is refused with a sentence.
- **(i)** A geoprocessing result over 20,000 characters is replaced by a preview and its length; a job shows its last 30 messages.
- **(j)** `find_address` returns address, location, score and a fixed subset of attributes; `maxLocations` 5 by default, at most 50.
- **(k)** Migration 153 is an *expand* step. An older node still signs in, finds and deletes apps, but cannot register one until it is upgraded, the same shape as [D-644](../architecture-debt.md).
- **(l)** The limits on self-made clients (ADR-342 §5.3, (h)) now count per organisation, because the count runs under the floor.
- **(m)** An organisation other than the default that had set the `mcp` switch reads the default (read tier) after the upgrade until it sets its own; the default organisation keeps its value.
- **(n)** A token asked for `/mcp` or for `/mcp/{id}` opens both and every other catalog of the organisation. The
  audience stays `mcp`. Binding a token to one catalog would need a new audience value per catalog, and a node one
  version older reads an audience it does not know as no audience, so during a rolling upgrade such a token would open
  everything an ArcGIS token opens. And nothing is gained: a catalog narrows what a model is offered, not what its member
  may do, and the same member can sign in at `/mcp` for every tool the tiers offer. §5.3's last sentence is amended.
- **(o)** *(2026-12-12)* ArcGIS's always-included tools are ours as: Search Portal Content → `search_items`, Describe
  Item → `get_item`, Describe Layer → `describe_service` (ours describes a service and its layers; there is no
  layer-only tool); Get GP Task Definition → `describe_gp_task`, Get GP Task Job Status → `gp_job_status`. "A task" is
  `run_gp_task` or a toolbox's `<toolbox>__<tool>`, which stand where ArcGIS's web tools do. They are offered within the
  tiers on, like every tool, and all five are in the read tier.
- **(p)** *(2026-12-12)* `/mcp/default` answers exactly as `/mcp`, in any letter case, and its resource URL is its own
  (`…/mcp/default`), so a client that signs in there is challenged and given metadata for the address it was given.
  No item can be named `default`, because a catalog's address is its 32-digit id.
- ~~**(g)** Step 4's repair of D-642 reverses ADR-342 §5.10 (e), which the owner confirmed on 2026-12-11. It is asked, not assumed, and step 4 waits for the answer.~~ **Answered the same day: repair it** (§5.4.3).

## 6. Consequences

**Positive.**

- A model can show a map, find a place, plan a route and run an analysis.
- An administrator offers a task-sized set of tools without writing code.
- Every organisation of a deployment gets all of this on its own.

**Negative.**

- `tools/list` makes a search as the caller when toolboxes may be tagged, so it costs one query more than before.
- A catalog's endpoint answers 404 to a caller who cannot see its item. A connector configured with a catalog URL then
  fails for members it was not shared with, which is right but may surprise.

**State.**

- Catalogs are items: an `item` row with its data, kept per organisation by the floor.
- Toolbox tags are the item's tags.
- No new setting is added.
- Migration 153 changes `oauth_app`'s key (step 4). It is shared state in the platform store; no node holds any of this
  in memory beyond a request.

## 7. Assumptions this decision rests on

- Every operation a tool needs is answered by an existing REST endpoint, as the caller. This was checked for each row
  of §5.1 against the server's routes on 2026-12-11.

## 8. Dependencies

- [ADR-341](ADR-341-an-ai-client-reaches-graticula-over-mcp.md) and
  [ADR-342](ADR-342-a-remote-mcp-connector-signs-a-member-in-through-oauth.md): MCP and its sign-in.
- [ADR-222](ADR-222-geoprocessing-is-built-in-analysis-tools.md) and [ADR-223](ADR-223-user-tools-run-sandboxed-on-grapy.md): analysis tools, and members' toolboxes behind their fence.
- [ADR-204](ADR-204-one-deployment-holds-several-organisations.md): several organisations.

## 9. Revisit triggers

- A client that cannot use a catalog's URL as its server address.
- A deployment that needs more than 50 toolbox tools in one listing.

## 10. Dissent

None recorded.

## Conditions

1. **Step 1 driven end to end.** A conformance test calls each tool of §5.1 against a fixture: a map comes back as an
   image, an address is found and reversed, a route is solved, and a toolbox task is described, run and its job read.
   First leg, 2026-12-11: `McpGisToolsThroughTheServerTests` (four tests) pass against the local fixture. A map comes back as image content whose PNG is the one REST draws. An address is found and reversed through a locator built from a point layer (the fixture has no default geocoder). A route is solved on a published network service, with the total REST gives. `System/SpatialAnalysisTools` `CreateBuffers` is described, submitted and followed to its results, and a synchronous print task runs. **Not covered: a member's toolbox task**, which needs Linux's fence (ADR-223) and was not added to a test. **DISCHARGED 2026-12-11** with that leg: `AToolboxTaggedMcpIsAToolTests` publishes a toolbox, describes its task with `describe_gp_task`, runs it and reads its job with `gp_job_status`, against the local fixture. *The reason given above was wrong*: a Windows fixture runs a toolbox unfenced (`Graticula:Tools:UnsafeUnfenced`), as `AToolboxIsPublishedAndRunTests` already said. What the local fixture lacked was the interpreter with grapy's packages; with one (`Graticula:Tools:Python`), the eight toolbox tests that had been put down to the environment pass too.
2. **Step 2 driven end to end.** Tagging a toolbox `mcp` lists its tasks as tools for a member who can see it and not
   for one who cannot. Calling one runs it, and removing the tag removes it. **DISCHARGED 2026-12-11**: `AToolboxTaggedMcpIsAToolTests` against the local fixture. Untagged, nobody is offered the tool. Tagged and private, its owner is offered it and a member of the user role is not, and that member's call is answered as an unknown tool. Shared with the organization, the member is offered it with `n` as an integer in its schema, and a call with 21 answers 42. With the tag taken off, neither is offered it, and the member may not set the toolbox's tags (403). Five unit tests (`McpToolboxToolsTests`) hold the name, the schema, the tier, the audit row and the cap of 50.
3. **Step 3 driven end to end, and Studio reviewed.** A catalog made in Studio offers only its tools at `/mcp/{id}`. It
   answers 404 to a member who cannot see it, and never offers a tier the organisation turned off. Studio's new-item
   form is reviewed by the ux-designer agent at 390, 320 and desktop widths. **DISCHARGED 2026-12-11** — the design
   review took five rounds at 1280, 390 and 320 px on the local fixture, with no DOM patching. The first round found
   that a catalog could not be made from Studio at all, because two of the form's ids were the Machines screen's. That
   is why `EveryConsoleIdIsUniqueTests` now fails on any id written twice in the console page; it found a second one,
   `editHead`, which is a class now. Later rounds fixed the Edit dialog's title, a Select all whose spoken name said
   the opposite of its text, a status that stayed after it stopped being true, the footer at 320 px, and a tier
   header that covered its own description. Round 5 found nothing. The server's half is measured:
   `AnMcpCatalogOffersItsToolsTests` adds a catalog of two tools and a name that is not one, and `/mcp/{id}` lists the
   two; a tool it does not carry is unknown there; an app item's id and a malformed id answer 404; a member of the user
   role is answered 404 while it is private and is offered its tools once it is shared with the organization; an
   `updateItem` of its text changes the next listing, and an administration tool it names is not offered because the
   tier is off. `A_catalog_is_a_resource_a_connector_signs_in_for_and_is_offered_its_tools_there` shows its metadata, its
   401 challenge, a sign-in for its URL, and the same token opening `/mcp`.
4. **Two organisations.** On the multi-organisation fixture, `/mcp` at each organisation's host offers that
   organisation's switch, catalogs and toolboxes, and a query answers that organisation's data only. **DISCHARGED 2026-12-11**: `AnMcpConnectorIsEveryOrganisationsOwnTests` on a two-organisation fixture served as a bound role. Each host's `/mcp` answers its own switch (one organisation off answers 404 while the other answers). The same service name holds one feature in one organisation and two in the other, and `query_features` counts each. A layer of one organisation is not found from the other, and `search_items` finds it only at home. CI's conformance job runs as the bound role `graticula_ci`, so the test runs there too and does not return early.
5. **D-642 repaired, with the built-in apps still everyone's.** One metadata client id signs a member in at two
   organisations. Pro's `arcgisprodesktop` still authorizes at a second organisation's host. **DISCHARGED 2026-12-11**: migration 153 keys `oauth_app` by `(tenant_id, client_id)`. Codes and refresh tokens name the organisation of the app they were issued through (`app_tenant_id`, filled by a trigger), so a built-in app's grants in a second organisation still point at its one row, and a second trigger keeps a built-in's id unique. The conformance test signs a member in with one metadata client id at both hosts (authorize, PKCE, resource, code, `whoami` over `/mcp`, refresh), and `arcgisprodesktop` completes an out-of-band sign-in at the second organisation and at the first. `AClientIdIsAnOrganisationsOwnTests` (Platform.Postgres, three tests) covers the store, a built-in app used from a second organisation, and an upgrade from 152 with rows in it.
