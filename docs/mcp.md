# AI clients over MCP

Graticula answers the [Model Context Protocol](https://modelcontextprotocol.io) (MCP), so an AI client such as
Claude Code or Claude Desktop can read a server's maps and data, edit features and, if you allow it, administer the
portal. The decision is [ADR-341](adr/ADR-341-an-ai-client-reaches-graticula-over-mcp.md).

**The client acts as you.** It sends a token you give it, and every tool is one or more ordinary REST requests run
through the server with that token. The client can do what you can do, and nothing more. A refused request comes back
to the model with the server's own words. Every change is audited with your name and `transport: mcp`.

The server implements MCP **2026-07-28** (per request, with `server/discover`) and **2025-11-25** (with
`initialize`) on the same endpoint, and also accepts 2025-06-18 and 2025-03-26. A client of either era connects without
any setting.

To use the same tools without leaving Graticula, see [the assistant inside Studio](assistant.md) (ADR-346): it uses
your organization's own Anthropic or OpenAI key, and the MCP switch below does not turn it on or off.

## 1. Turn it on

MCP is on by default with the **read** tools only. An administrator with `admin:manageServer` changes this in
Studio, at **Organization › Settings › AI assistants › AI clients (MCP)** (`/studio/orgai`), or through the API:

```text
GET /admin/settings/mcp
PUT /admin/settings/mcp     {"enabled": true, "edit": true, "admin": false}
```

| Switch | What the client gets |
|---|---|
| Off | `/mcp` answers 404. |
| On | The read tools. |
| On + edit | Also the edit tools. |
| On + administration | Also the administration tools. |

A tier that is off is not listed and cannot be called. A tier that is on is still limited by the caller's role: a
viewer who connects sees no edit tools, because their role cannot edit.

## 2. Get a token

Two kinds of token work. Use the one that matches what you want the client to do.

- **A session token from `POST /rest/auth/login`.** This is the only kind that reaches the administration tools.

  ```sh
  curl -s -X POST https://gis.example.org/rest/auth/login \
       -H 'Content-Type: application/json' \
       -d '{"name":"alice","password":"…"}'
  ```

  The answer's `token` is the value. It expires with the session; after that the client receives 401 and you sign
  in again.
- **A token from `generateToken`, or a service account's API key**
  ([ADR-200](adr/ADR-200-service-accounts-sign-in-with-api-keys.md)). These reach the read and edit tools only.
  ArcGIS-scope tokens cannot open the administration API, so a client that holds one is not offered the
  administration tools.

Keep the token out of shared files and out of command lines that others on the machine can read.

## 3. Claude Code

Over HTTP, directly to the server:

```sh
claude mcp add --transport http graticula https://gis.example.org/mcp \
  --header "Authorization: Bearer $GRATICULA_TOKEN"
```

Over stdio, through the bridge program (section 5):

```sh
claude mcp add graticula \
  --env GRATICULA_URL=https://gis.example.org \
  --env GRATICULA_TOKEN_FILE=/home/alice/.graticula/token \
  -- dotnet /opt/graticula-mcp/Graticula.Mcp.Stdio.dll
```

Then run `/mcp` in Claude Code to see the server and its tools.

## 4. Claude Desktop

Claude Desktop starts local programs, so it uses the stdio bridge. Add this to `claude_desktop_config.json`
(*Settings › Developer › Edit Config*):

```json
{
  "mcpServers": {
    "graticula": {
      "command": "C:\\Tools\\graticula-mcp\\graticula-mcp.exe",
      "env": {
        "GRATICULA_URL": "https://gis.example.org",
        "GRATICULA_TOKEN_FILE": "C:\\Users\\alice\\.graticula\\token"
      }
    }
  }
}
```

`graticula-mcp.exe` is the release download (§5). If you built the bridge yourself, use `"command": "dotnet"` and
`"args": ["C:\\Tools\\graticula-mcp\\Graticula.Mcp.Stdio.dll"]` instead.

Restart Claude Desktop after you change the file.

### ChatGPT desktop

ChatGPT's desktop app and its `codex` command line read `~/.codex/config.toml`:

```toml
[mcp_servers.graticula]
command = 'C:\Tools\graticula-mcp\graticula-mcp.exe'

[mcp_servers.graticula.env]
GRATICULA_URL = "https://gis.example.org"
GRATICULA_TOKEN_FILE = 'C:\Users\alice\.graticula\token'
```

Restart the app after you change the file, choose **Codex** in the menu at the top left, and start a new chat: the
*ChatGPT* choice there runs in OpenAI's cloud and does not see servers set up on your computer.

If the server lets connectors sign in (section 4a), the app can use it without `graticula-mcp` or a token file:

```toml
[mcp_servers.graticula]
url = "https://gis.example.org/mcp"
```

Then run `codex mcp login graticula`, which opens the server's sign-in page.

With `graticula-mcp`, this client speaks MCP 2026-07-28, which needs a `graticula-mcp` released
after v2.0.23; an older one is refused with *The MCP-Protocol-Version header ('') must be the revision the message names*.

## 4a. claude.ai custom connector (and any remote MCP client that signs in)

A remote connector sends no header: it asks `/mcp`, is told where to sign in, and sends the member to this server's sign-in
page ([ADR-342](adr/ADR-342-a-remote-mcp-connector-signs-a-member-in-through-oauth.md)). It is **off** until an administrator
switches it on.

**What the administrator switches on**, in Studio under *Organization › Settings › AI assistants › AI clients (MCP)*:

1. **Answer AI clients at the MCP endpoint** (the card's first box), and the tiers wanted. A connector can read and, if *edit* is on,
   edit as the member who signs in: features and attachments, and forms, web maps and dashboards. It cannot use the
   administration tools, which include sharing and deleting an item.
2. **Let remote connectors sign in.**
3. Then one of:
   - register the connector as an app (*Organization › Apps*) with the return address
     `https://claude.ai/api/mcp/auth_callback`, and give claude.ai its client id; or
   - **Let a connector register itself**, which is what claude.ai does by default; or
   - **Let a connector identify itself by its web address**, for a client that names a web page describing it instead of being added.

   The last two let anybody who can reach the server add a connector; its name is shown to the member on the sign-in page, and
   the member still has to sign in and agree. Unused ones are removed after an hour, one address may hold at most twenty, and
   turning sign-in off turns both off. Turn on only what is needed.

**The URL to paste** into claude.ai (*Settings › Connectors › Add custom connector*) is the server's MCP address:

```text
https://gis.example.org/mcp
```

It must be reachable from the internet over `https` with a certificate claude.ai trusts. Claude Code is added the same way
without a header:

```sh
claude mcp add --transport http graticula https://gis.example.org/mcp
```

and then `/mcp` in a session, *Authenticate*. A token lasts thirty minutes and is renewed by the client; a connector is cut
off by removing its app (*Organization › Apps*) or by switching sign-in off.

## 4b. Several people, several organisations

- **Each person connects their own client and signs in as themselves.** In one organisation, every member adds the same
  address (`https://<your organisation>/mcp`) to their own client, and each gets their own token. The model then acts as
  that person, with that person's role and sharing, and nobody else's. On claude.ai's Team and Enterprise plans an
  administrator can add the connector once for the whole team, but each person still signs in.
- **On a deployment that holds several organisations** (each at its own host name), each organisation's `/mcp` is at its
  own host and answers its own switch, its own content and its own members. A member of one organisation is an outsider
  at another's host. The switch is set by each organisation's own administrator.
- **The same client can sign in at every organisation.** Each organisation keeps its own record of a client that
  registers with it, so one client id can be in use at several organisations at once (ADR-344 §5.4). Built-in apps such as ArcGIS Pro and Field Maps stay one
  record that every organisation reads.

## 4c. Catalogs: a chosen set of tools at an address of its own

An MCP catalog offers AI clients only the tools you choose, for one task or one team. A model given fewer tools
chooses better among them.

1. In Studio, **Content › New item › MCP catalog**. Under **Catalog details**, give it a name (at most 50
   characters) and, if you want, a description (at most 1,024), which becomes the item's summary. Under **Catalog
   components**, tick its tools. Only the tools you are offered now are listed, grouped as Read, Edit and
   Administration. Then **Create MCP catalog**.
2. Its URL is shown when it is made, and on its item page under **Details**: `https://<your organization>/mcp/<item id>`.
   Add that address to your client in place of `/mcp`. **Catalog components › Edit** changes its tools.
3. Share it like any item. Somebody who cannot see it gets 404 at its address.

A catalog never offers more than `/mcp` would. A tool in a tier the organization turned off is not offered, and
every tool still runs as the person who connected, with their permissions. Sharing a catalog shares its address, not
data. A toolbox's tool can be in a catalog by its `<toolbox>__<tool>` name.

As in ArcGIS Enterprise, every catalog also includes `search_items`, `get_item` and `describe_service`, whatever it
names, and `describe_gp_task` and `gp_job_status` once it has `run_gp_task` or a toolbox's tool. The form shows them
ticked and locked (ADR-344 §5.8 (o)).

`/mcp/default` is the same as `/mcp`: it is ArcGIS Enterprise's address for the default catalog, so a client set up for
ArcGIS can be given it unchanged.

Through the portal API, a catalog is an item of type `MCP Catalog` whose text is `{"tools": ["search_items", ...]}`,
added with `addItem` and changed with `updateItem`. A name that is not a tool is ignored.

A client that signs in (OAuth) for a catalog's address gets a token that opens `/mcp` and every other catalog too, because
a catalog chooses what is offered and is not a permission (ADR-344 §5.8 (n)).

## 5. The stdio bridge, `graticula-mcp`

`src/Graticula.Mcp.Stdio` is a small program that an MCP client starts. It reads JSON-RPC lines on stdin, sends each
one to `<GRATICULA_URL>/mcp` with your token, and writes each answer on stdout. It has no tools of its own, so both
transports always offer the same tools.

From v2.0.1, every release on GitHub carries it for Windows, Linux and macOS (x64 and Arm64), as
`graticula-mcp-<version>-<platform>.zip` or `.tar.gz`. It is self-contained: unpack it and run `graticula-mcp`
(`graticula-mcp.exe` on Windows); no .NET is needed. On macOS, a file downloaded through a browser may need
`xattr -d com.apple.quarantine graticula-mcp` before it will start.

Or build it with the .NET 9 SDK:

```sh
dotnet publish src/Graticula.Mcp.Stdio -c Release -o /opt/graticula-mcp
```

It is not in the server image ([D-636](architecture-debt.md)).

| Setting | Meaning |
|---|---|
| `GRATICULA_URL` or `--url` | The server's address, without `/mcp`. Required. |
| `GRATICULA_TOKEN` | The token. |
| `GRATICULA_TOKEN_FILE` or `--token-file` | A file that holds the token. Used when `GRATICULA_TOKEN` is not set. |
| `GRATICULA_INSECURE_TLS=1` | Accept a certificate the system does not trust. For test servers only. |

There is no `--token` argument, because other processes can read a command line. With no token, the client is
anonymous and sees what the public sees. The bridge refuses to send a token over plain `http` to another machine.

## 6. The tools

**Read** (always offered while MCP is on):

| Tool | What it does |
|---|---|
| `whoami` | Who the token belongs to, their role and privileges. |
| `server_status` | Whether the server is healthy; for an administrator also the store, version and certificate. |
| `search_items` | Search portal content. |
| `get_item` | One item's details. |
| `list_groups` | Groups the caller can see. |
| `list_services` | Services in the directory, by folder. |
| `describe_service` | A service's document and its layers' fields. |
| `query_features` | Query a layer: where clause, fields, geometry, statistics, paging. |
| `export_map` | Draw a map service for an extent and return it as a PNG image (at most 2,048 pixels a side, 800 x 600 by default), with the extent and scale as text. |
| `find_address` | Candidates for an address or place from the organization's geocoder (`Utilities/Geocode`), or from a locator named by `locator`: address, location, score and a few attributes. |
| `reverse_geocode` | The address or place nearest a point, from the same geocoder or locator. |
| `solve_route` | The best route through two or more stops on a network service (the first one the caller can see unless `service` names one): length, time, directions, and the line only if asked. |
| `describe_gp_task` | A geoprocessing service's tasks, or one task's parameters. The services are `System/SpatialAnalysisTools`, `System/RasterAnalysisTools` and members' toolboxes (`Tools/name`). |
| `gp_job_status` | A geoprocessing job's status and messages and, once it has succeeded, its result values (a value too long to read is cut to a preview). |

**Edit**:

| Tool | What it does | Notes |
|---|---|---|
| `apply_edits` | Add, update and delete features. | Destructive. |
| `add_attachment` | Attach a file (at most 512 KiB) to a feature. | |
| `delete_attachments` | Delete attachments. | Destructive. |
| `run_gp_task` | Run a geoprocessing task as the caller: `execute` for a synchronous task, `submitJob` for an asynchronous one, whose job `gp_job_status` follows. | A task may write (a toolbox's own code, an analysis that saves a layer), so it is here and not among the reads. Describe the task first. |
| `create_form` | Make a form (XLSForm) as a new private item. Name a hosted layer (`service`, `layer`) and each field a person fills in becomes a question, with a location question for its geometry and a choice list for a coded-value domain; answers are written to that layer. Or pass `questions`, or the whole `model`. `publish: true` publishes it at once. | Needs the privilege to create content; publishing needs the privilege to publish. Fields it cannot ask are listed in `leftOut`. |
| `create_web_map` | Make a web map as a new private item over OpenStreetMap, with the layers named (`folder/name` for all of a service's layers, `folder/name/3` for one) and a pop-up on each from its fields. Or pass the whole `document`. | At most 25 layers. |
| `create_dashboard` | Make a dashboard as a new private item: an empty one with its title in the header, to be laid out in Studio's designer, or the one `document` describes. | A `document` is not checked beyond being an object, as `addItem` does not check one. |
| `update_item` | Change an item's `title`, `snippet`, `description`, `tags` (replaces them), `accessInformation` or `licenseInfo`, by the portal's own `update`. Only what is sent changes; an empty string clears a text. | Its owner or an administrator (the route decides). A field the item does not keep is refused and nothing changes. Answers with `before`. |
| `update_web_map` | Change a web map: `addLayers` (as `create_web_map` names them), then one `layer` (its id in the map, or its title) with `remove`, `position`, `visible`, `opacity`, `layerTitle`, `filter`, `renderer`, `popupInfo` or `labelingInfo`; `basemap` (`osm` or `none`); or the whole `document` alone. | Saved as Studio's map saves it, keeping its title, summary and sharing. A `filter` is tried on the layer first; a `renderer` is `simple`, `uniqueValue` or `classBreaks`. Answers with `before.document`. |
| `update_form` | Change a form: `addQuestions` (as `create_form`'s `questions`, after `after` or at the end), `removeQuestions` by name, `changeQuestions` (`label`, `required`, `hint`, `choices`); or the whole `model` alone. | Saved as the form designer saves it, and checked as an upload is. A published form is saved as a draft: it is **not** republished, and the answer says so (`republish`). Answers with `before.model`. |
| `update_dashboard` | Change a dashboard: `addWidgets` (`indicator`, `list`, `chart`, `map`, `details`, in the shapes the designer writes), `removeWidgets` by id; or the whole `document` alone. | Saved through the item's `update`, as the designer saves it. Answers with `before.document`. |

**Undoing a change.** Each `update_*` tool answers with a `before` object. Send it back to the same tool as its arguments
and the item is as it was: `update_item` with the old values it holds, `update_web_map` and `update_dashboard` with
`document: before.document`, `update_form` with `model: before.model`. A restore returns its own `before`. What the tools
do not touch is not restored: sharing, owner, the item's picture, whether a form is published (ADR-347).

A made item is private to its maker; `share_item` shares it. Each answer gives the item's id and its page in Studio
(ADR-345).

**Your organization's own toolboxes.** A Python toolbox (ADR-223) can be offered to AI clients: on its page, its owner
ticks *Offer its tools to AI clients*, which tags it `mcp` (or `PUT /content/toolboxes/{name}/tags`). Each of its tools
is then listed as a tool of its own, named `<toolbox>__<tool>` in lower case, with the tool's parameters as its
arguments. It is in the edit tier, and it is listed only to a signed-in member who may run the toolbox, because it is
read from `/content/toolboxes` as that member at every listing. At most 50 are listed, newest toolbox first. Untick
the box and the tools are gone from the next listing.

**Administration** (a session from `/rest/auth/login` only):

| Tool | What it does | Notes |
|---|---|---|
| `list_data_sources` | Registered data sources, and the tables in one that could be published. | Read-only. |
| `publish_table` | Publish a registered table as a service. | |
| `start_service`, `stop_service` | Start or stop a service. | `stop_service` is destructive. |
| `share_item` | Share an item with everyone, the organization or groups. | |
| `delete_item` | Delete an item; it goes to the recycle bin unless `permanent` is true. | Destructive. |
| `create_member` | Add a member. The issued password is not shown to the model. | |
| `update_member`, `set_member_role` | Change a member's user type, enable or disable them, or change their role. | |
| `delete_member` | Delete a member. | Destructive. |
| `create_group`, `update_group`, `delete_group` | Manage groups. | `delete_group` is destructive. |

Each tool carries MCP annotations (`readOnlyHint`, `destructiveHint`, `idempotentHint`, `openWorldHint: false`), so
a client can ask you before it runs a destructive one.

The server also lists each FeatureServer as an MCP resource, `graticula:///rest/services/{name}/FeatureServer`.

## 7. Limits and safety

- A query returns 100 records by default and at most 2,000. An answer to the model is cut at 100,000 characters,
  with a sentence that says how to ask for less.
- Each tool call has 60 seconds and 4 MiB of server answer. `export_map` sends its picture as an MCP image block
  after the usual two text blocks; one that does not fit in 4 MiB is refused with a sentence asking for a smaller one.
- Values whose names contain `password`, `token`, `secret`, `apikey` or `credential` are removed before an answer
  reaches the model.
- Every answer starts with a note that the data is data, not instructions, because feature attributes and item
  descriptions are written by people and can contain text aimed at the model.
- The endpoint refuses a browser request from another origin (403), a token in the query string (400), and a body
  larger than 1 MiB (413). It keeps no session.
- MCP's OAuth sign-in is off until an administrator allows it (section 4a); otherwise, and always for the stdio bridge,
  the client sends a bearer token you give it. A connector that signed in never uses the administration tools, by owner
  decision ([D-641](architecture-debt.md)).
