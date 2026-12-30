# ADR-346 — An assistant inside Studio

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` that the assistant can do nothing its user cannot, because it calls the same tools as the user · `MEDIUM` for the defaults of §5.9 (INFERRED) · `LOW` that both providers behave as their documentation says until a real key has driven each (conditions 1 and 2) |
| **Decided** | 2026-12-12 |
| **Supersedes** | — (builds on [ADR-341](ADR-341-an-ai-client-reaches-graticula-over-mcp.md), [ADR-344](ADR-344-mcp-catalogs-and-the-gis-tools-behind-them.md) and [ADR-345](ADR-345-mcp-makes-forms-web-maps-and-dashboards.md)) |
| **Superseded by** | — |

---

## 1. Context

[ADR-345](ADR-345-mcp-makes-forms-web-maps-and-dashboards.md) gave an MCP client the tools to make a form, a web map
and a dashboard. A person using them still leaves Graticula: they open Claude or ChatGPT, connect it to the server, and
ask there. The owner asked for the same thing **without leaving Graticula** (*"ama graticula içinden çıkmadan bunu
yapmak"*, 2026-12-12). They then took four decisions, each through a question:

- **Whose key.** Each organization enters its own provider API key. Graticula does not ship a key, and with no key there
  is no assistant.
- **Which providers.** Anthropic (Claude) and OpenAI (ChatGPT's models), *"şimdilik bu ikisi"*.
- **Confirmation.** *"bunu da soralım. kullanıcı seçebilsin"*: each user chooses whether the assistant asks before
  every change or makes changes directly.
- **Order.** v2.0.7, then the tools (ADR-345, v2.0.8), then this.

A Claude or ChatGPT *subscription* is not an API key. Both providers bill API use separately, from a console account. The
owner was told this when they chose the providers. It is restated here because the admin screen must say it too.

## 2. Alternatives considered

### Alternative A — embed the provider's own chat in a frame

Both providers have consumer chat products, and each can connect to an MCP server as a connector. A frame would show
their page inside Studio. It is rejected because neither product can be framed by a third-party origin. It would also
need each user to have their own subscription and to connect the server by hand. Then the assistant would be the
external client of ADR-341 with a border around it, not a part of Graticula.

### Alternative B — the browser calls the provider directly

Studio's script calls the provider's API with the organization's key, and the tools run in the browser through the REST
API the user already holds a token for. This needs no new server code for the loop. It is rejected because the key would
reach every user's browser, and from there anyone could take it. A key that only an administrator may read cannot be
sent to every member's page.

### Alternative C — chosen: the server runs the conversation, with the tools in process

The browser sends a turn to Graticula. Graticula calls the provider with the organization's key, which never leaves the
server. When the model asks for a tool, Graticula runs it with `McpServer.HandleAsync` as the signed-in user, which is
exactly how `/mcp` runs it. The same tools, tier checks, privileges and audit apply, and no second copy of any tool
exists. A change waits for the user's approval when they have chosen to confirm.

## 3. Counterarguments to the preferred option

- **Graticula becomes an LLM client, and it is a GIS server.** True, and the client is small: one port with two
  adapters, and the conversation state lives in the browser. The tools, which are the expensive part, already exist.
  §6 names what this costs.
- **Organization data goes to a third party.** It does. Every tool result the model reads is sent to the provider under
  the organization's own account. This is the decision the administrator makes when they enter a key, and the switch
  says so in those words (§5.3). An organization that may not send data out does not enter a key.
- **The transcript in the browser can be edited.** A user can change what the model is told happened. It does not let
  them do more than they can already do: every tool runs with their own authority, and they can call the same REST API
  directly. Keeping the transcript on the server would need state that survives between nodes, and the threat it removes
  does not exist.
- **Two providers double the surface.** They do. One provider would halve the adapters, and the owner asked for two.
  The port is the cost of that, and the third provider is then an adapter rather than a design.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The tools an MCP client calls already run in process as the caller | `McpServer.HandleAsync` with `InProcessRest`, which forwards the caller's `Authorization` header | [McpEndpoints.cs](../../src/Graticula.Host/Mcp/McpEndpoints.cs), [InProcessRest.cs](../../src/Graticula.Host/Mcp/InProcessRest.cs) |
| Studio's requests carry a Bearer token, so the inner requests carry the user's authority | `headers.Authorization = "Bearer " + token` | [console.js](../../src/Graticula.Host/wwwroot/console.js) |
| Secrets in the platform store are sealed with a versioned key | `SecretProtector`, used for webhook and identity-provider secrets | [SecretProtector.cs](../../src/Graticula.Platform/Secrets/SecretProtector.cs) |
| Anthropic's Messages API and OpenAI's Chat Completions API both take tool definitions as JSON Schema and return tool calls with an id the result is matched to | Provider documentation | platform.claude.com, platform.openai.com |
| Both have an official .NET SDK: `Anthropic` 13.20.0 (Apache-2.0) and `OpenAI` 2.15.0 (MIT) | NuGet package metadata | [DEPENDENCY-LICENSES.md](../../DEPENDENCY-LICENSES.md) |

Whether each provider *works* end to end with a real key is not yet evidence: the tests drive the adapters against a
local stand-in for each API. Conditions 1 and 2 ask for the real thing.

## 5. Decision

### 5.1 Where it is

Studio has an **Assistant** panel. It opens from the top bar for a signed-in member when the organization has an
assistant turned on. With no provider and key, nothing is shown, not even a disabled button.

### 5.2 A port, two adapters

`IAssistantModel` takes the conversation and the tool definitions in Graticula's own types and returns the model's next
message: text, tool calls, or both. `AnthropicAssistantModel` uses the official Anthropic SDK, and
`OpenAiAssistantModel` uses the official OpenAI SDK (Chat Completions). No SDK type crosses the port. An architecture
test fails the build if one appears outside its adapter.

### 5.3 The administrator's switch

`GET` and `PUT /admin/settings/assistant` (privilege `AdminManageServer`), and the same in Studio under Organization ›
Settings. The setting holds the provider (`off`, `anthropic`, `openai`), the model, the key and whether changes are
allowed (§5.4). The key is write-only: it is sealed with `SecretProtector`, and reading the setting returns only that a
key is set and its last four characters. Studio tries a new key against the provider's `models` endpoint before saving
it, and keeps nothing the provider refuses; the API itself accepts any key, as an administrator may set one ahead of an
outage. The switch says, before it is saved: *Conversations, and the content the
assistant reads to answer them, are sent to Anthropic (or OpenAI) under your organization's account and billed there. A
Claude or ChatGPT subscription is not an API key.*

The model list for OpenAI comes from the key's own `models` endpoint after it is entered, so Graticula names no OpenAI
model of its own. For Anthropic the default is `claude-opus-5-5`, and the same list is offered.

*(Amended 2026-12-12 by [ADR-348](ADR-348-the-assistant-in-every-place.md), by owner decision: the setting is no longer
one provider and one key. It holds up to eight **connections**, each Anthropic, OpenAI or an OpenAI-compatible server
at an address the administrator gives (a third provider, `compatible`, through `OpenAiAssistantModel`), and each
**place** (Studio's panel, Map Viewer's panel, and four helpers beside fields) names the connection and model it uses.
The key handling of this section is unchanged and applies to each connection. This section's shape was never released,
so nothing reads it.)*

### 5.4 Which tools

The assistant offers the tools `/mcp` would list for the same user, from the read and edit tiers. The administration
tier is offered only when the administrator turns it on for the assistant. The MCP switch does not decide this: an
organization may want the assistant and no external MCP clients, or the opposite.

*(Extended 2026-12-12 by [ADR-347](ADR-347-mcp-changes-existing-items.md): the edit tier now also holds `update_item`, `update_web_map`, `update_form` and `update_dashboard`, which change an item that exists. Each answers with a `before` that, sent back to the same tool, restores the item: the assistant's *Undo* is that call. The approval card for them is not written by this ADR; an unknown edit-tier tool is shown by its name and arguments.)*

### 5.5 A turn

`POST /content/assistant/turn` carries the conversation so far, the user's new message or their answers to the changes
waiting for approval, and the user's choice of mode. The server runs the loop:

1. It calls the model with the conversation and the tools.
2. It runs a read-tier tool at once and gives the model its result.
3. It runs an edit- or admin-tier tool at once in *direct* mode. In *confirm* mode it stops and returns the call to the
   browser, which shows what the tool will do with Approve and Decline. The next turn carries the answer. A declined call
   goes back to the model as *The user declined this change*.
4. It stops when the model answers without asking for a tool, or after 16 calls to the model, and says so.

The conversation comes back to the browser, which keeps it for the tab's session. A provider's opaque parts, such as a
signed thinking block, travel in it unread, and they are dropped if the provider changes mid-conversation.

### 5.6 Audit

Each edit and administration call writes the `mcp.call` audit row that `/mcp` writes, with `transport: "assistant"`. A
read is not audited, as on `/mcp`.

### 5.7 Limits

At most 16 model calls in a turn. A tool result is cut at `McpServer.TextCeiling` characters. A model answer is at most
8,192 tokens. A provider's failure (bad key, no credit, rate limit) is shown to a member as a sentence they can act on;
an administrator also sees the provider's own words, request id included (`details`).

### 5.8 What it is not

It is not a chat product: there is no history between sessions and no sharing of conversations. It does not hold a key
for a user, and it does not run without the organization's key.

### 5.9 INFERRED — for the owner to confirm

- **(a)** The default mode is *ask before each change*. A user's choice is kept in their browser.
- **(b)** The administration tier is off for the assistant by default.
- **(c)** The conversation is kept in the browser for the tab's session, not on the server.
- **(d)** 16 model calls in a turn, 8,192 tokens in an answer.
- **(e)** No streaming in the first version: the panel shows that the assistant is working, then the answer.
- **(f)** The assistant uses the user's own privileges, and an anonymous visitor has no assistant.

## 6. Consequences

- **Positive.** A member makes a form, a map or a dashboard by describing it, without leaving Studio. Every capability it
  has is a tool `/mcp` already has, so adding a tool adds it to both.
- **Negative.** Two SDK dependencies, and their updates. **And they bring the 10.x line of .NET's extension
  libraries into a .NET 9 server**: every Anthropic SDK from 11.0.0 on depends on `Microsoft.Extensions.AI.Abstractions`
  10.x and `System.Text.Json` 10.x, so `Microsoft.Extensions.DependencyInjection.Abstractions`, `Options`,
  `Configuration.Abstractions`, `Logging.Abstractions`, `Primitives`, `System.Text.Json` and `DiagnosticSource` are
  loaded at 10.x from the application's folder instead of from the shared framework, 18 files in all (measured
  against the 2.0.8 image, 2026-12-12). They are backward-compatible and every suite passes with them, but they are the
  framework's libraries and are no longer upgraded with it. Moving the server to .NET 10 makes this go away. Provider API changes reach the adapters. An organization's
  data leaves the server whenever the assistant reads it, by the administrator's choice.
- **Ports created.** `IAssistantModel`.
- **State.** One setting per organization (`assistant`), with a sealed key. No conversation is stored.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | Each provider's API accepts the tool definitions MCP lists, as JSON Schema, unchanged | Tested against local stand-ins; condition 1 and 2 |

## 8. Dependencies

**Depends on:** [ADR-341](ADR-341-an-ai-client-reaches-graticula-over-mcp.md) (the tools and tiers),
[ADR-344](ADR-344-mcp-catalogs-and-the-gis-tools-behind-them.md), [ADR-345](ADR-345-mcp-makes-forms-web-maps-and-dashboards.md),
ADR-002 §4.7 (secrets at rest).

**Depended on by:** —

## 9. Revisit triggers

- A third provider is asked for: it is an adapter, and this ADR is amended.
- A provider's SDK changes its tool-call shape.
- An organization asks to keep conversations.

## 10. Dissent

None recorded.

## Conditions

1. **A real Anthropic key drives the panel to make a form from one sentence**, in confirm mode, and the form takes an
   answer. **DISCHARGED 2026-12-26** on dev.graticula.com with the owner's Anthropic key and `claude-haiku-5-5`: from
   one sentence, in confirm mode, the panel proposed `create_form`, the card was approved, and the form *zz panel form
   1226* was made, published from Studio and answered (`sign_damaged = yes`, read back from its layer). A second run
   through `/content/assistant/turn` made and published *zz asst check 1226* the same way. The night's other real-model
   turns (ADR-348 condition 1) found faults in the panel, recorded there.
2. **The same with a real OpenAI key.**
3. **ux-designer reviews the panel and the administrator's switch**, and its findings are fixed or answered. **DISCHARGED 2026-12-12** — four rounds on the
   local fixture at 1440, 1024, 390 and 320, light and dark. Round 1 said rework with ten findings: the decision buttons
   were cut off on a phone, a refused key read as On, members were shown the provider's raw error, and the panel covered
   the page. All ten were fixed, except `#fff` on the accent, which stays because `button.primary` uses it too and there
   is no token for it; the reviewer accepted that. Rounds 2–4 closed the 320 px card, which now hides the composer while
   a change waits, and returned the focus after a failed turn. Verdict: ship. Not measured: axe, which was blocked in the
   reviewer's session, and the focus after a successful turn, which needs a real key (condition 1).
