# ADR-342 — A remote MCP connector signs a member in through OAuth, on the server's one authorization server

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` that the flow follows the specification it cites · `MEDIUM` for the defaults and limits (§5.10, confirmed by the owner 2026-12-11) · `LOW` that claude.ai itself completes it against a deployment, which was not tried (condition 2) |
| **Decided** | 2026-12-11 |
| **Supersedes** | — (narrows [ADR-341](ADR-341-an-ai-client-reaches-graticula-over-mcp.md) §6 "No OAuth" and its conditions 4–5) |
| **Superseded by** | — |
| **Extended by** | [ADR-344](ADR-344-mcp-catalogs-and-the-gis-tools-behind-them.md), 2026-12-11: a catalog's endpoint is a protected resource of its own, and reverses §5.10 (e) by owner decision the same day: a client id is unique per organisation (D-642) |

---

## 1. Context

[ADR-341](ADR-341-an-ai-client-reaches-graticula-over-mcp.md) gave `/mcp` a bearer token its user is handed. Claude Code
takes that in a header; **claude.ai's custom connectors and Claude Desktop's remote connectors do not take a header at
all.** They send an unauthenticated request, expect a 401 that says where to sign in, and then run the MCP authorization
flow ([D-635](../architecture-debt.md)). Without it a remote connector cannot reach a deployment.

The server already has an OAuth 2.0 authorization server for ArcGIS apps
([ADR-076](ADR-076-oauth-for-registered-apps.md), `OAuthEndpoints.cs`): authorization code with PKCE,
rotating refresh tokens, an administrator-registered app list, a consent page. What it lacks is what the MCP profile adds
on top: discovery documents, a resource the token is *for*, and a way for a client nobody registered to arrive.

Specifications read for this decision, not recalled:

- MCP authorization, revision 2025-11-25 — <https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization>:
  *Authorization Server Location*, *Protected Resource Metadata Discovery Requirements*, *Client Registration Approaches*,
  *Resource Parameter Implementation*, *Token Audience Binding and Validation*, *Access Token Privilege Restriction*,
  *Open Redirection*, *Error Handling*.
- RFC 9728 §2, §3.1, §5.1 (protected resource metadata and its `WWW-Authenticate` parameter); RFC 8414 §2 (server metadata);
  RFC 8707 §2 (`resource`); RFC 7591 §2, §3.2.2 (dynamic registration); RFC 8252 §7.3 and §8.4 (loopback redirects);
  RFC 6750 §3 and RFC 6749 §5.2 (error shapes); OAuth 2.1 draft (PKCE `S256` mandatory, exact redirect match, refresh
  token rotation for public clients); draft-ietf-oauth-client-id-metadata-document-00.
- Anthropic's connector documentation, for what claude.ai does: it needs the 401 to start, calls back to
  `https://claude.ai/api/mcp/auth_callback`, and registers by dynamic registration or presents a metadata document as its
  id; Claude Code does the same with a loopback redirect.

## 2. Alternatives considered

### Alternative A — Accept the token the user pastes, for ever (ADR-341 as it stood)
Nothing to build, and no remote connector can reach the server. Rejected: it is the problem.

### Alternative B (chosen) — The existing authorization server grows the MCP profile, and everything new is off until an administrator turns it on
One issuer, one consent page, one token store. The protected resource says where it is; the authorization server learns the
`resource` parameter and an `audience`; self-registration and metadata-document clients are two further switches.

### Alternative C — A second, MCP-only authorization server under `/mcp/oauth`
Isolates the change, and duplicates codes, refresh rotation, consent, the client list and its audit, so every fix to one
has to be made twice ([D-130](../architecture-debt.md)'s shape). Rejected.

### Alternative D — Delegate sign-in to an external identity provider (the specification's third-party option)
Solves a different problem: this server already has members, passwords, SAML/OIDC/PKI sign-in
([ADR-076](ADR-076-oauth-for-registered-apps.md), the identity providers) and the connector must act as *that*
member. Rejected.

## 3. Counterarguments to the preferred option

- **Dynamic registration lets anybody who reaches the server add a client whose name is then shown on a consent page.** True,
  and the specification names it as a risk, which is why it is its own switch, off, rate-limited, capped and swept (§5.3),
  and why the consent page still needs a member to sign in and agree.
- **Fetching a URL a client names is a request forgery primitive.** True; the fetch is the webhook's, under
  [ADR-266](ADR-266-a-webhook-tells-another-system-what-changed.md)'s rules (no private or link-local targets, resolved address
  pinned, bounded size and time), and is its own switch, off.
- **A bearer token for `/mcp` that works on every other route is a confused deputy.** Avoided by audience binding (§5.4).

## 4. Evidence

- `McpAuthorizationTests` (unit, 20 tests, all pass): resource canonicalisation, the challenge, the
  registration rules, the metadata document rules and the SSRF refusals.
- `OAuthStoreTests` against PostgreSQL, 13 pass: resource persistence, atomic rotation with the code's lineage kept (a replayed
  code still revokes what it produced), an expired token refused rotation, the limit and the sweep of self-made clients, a
  metadata client refreshed in place and never overwriting a registered app.
- `McpAuthorizationConformanceTests` against the fixture (four tests): a headless client's whole flow — the 401, the
  protected resource document, the server metadata, registration, authorize with PKCE and `resource`, the code exchange, a
  call to `/mcp` as the member, refresh with rotation, replay refused, the audience refused on other routes, removal of the
  client, the audit rows — and the refusals: wrong redirect, missing or wrong `resource`, no PKCE or `plain`, registration
  off, sign-in off, forged-target documents.
- **A real client.** Claude Code 2.1.295 was given `claude mcp add --transport http … https://127.0.0.1:18740/mcp` with no
  header. `claude mcp list` reported *Needs authentication*, and the server's log shows it fetched
  `/.well-known/oauth-protected-resource/mcp` and `/.well-known/oauth-authorization-server`. The browser step was **not**
  driven: it needs an interactive session (`/mcp` then *Authenticate*), which this run did not have. See condition 2.

## 5. Decision

### 5.1 Three switches, all off

`GET/PUT /admin/settings/mcp` ([ADR-341](ADR-341-an-ai-client-reaches-graticula-over-mcp.md) §5.7) gains `signIn`,
`registerDynamic` and `registerMetadata`, stored in the same value. None is meaningful while MCP itself is off, and the two
registration switches are meaningless without `signIn`; the server stores them as such. While `signIn` is off nothing in this
ADR is reachable: the documents answer 404, registration answers 404 and an anonymous `/mcp` request is answered as ADR-341
§5.3 has it. Existing deployments are therefore unchanged until an administrator acts.

### 5.2 Discovery (MCP authorization §Authorization Server Location; RFC 9728, RFC 8414)

With `signIn` on, an anonymous or refused `/mcp` request is answered `401` with
`WWW-Authenticate: Bearer resource_metadata="<origin>/.well-known/oauth-protected-resource/mcp", scope="mcp"` (RFC 9728 §5.1;
`error="invalid_token"` when a token was sent and refused, RFC 6750 §3). That document names this origin as its one
authorization server and the resource `https://host/mcp`. The server's metadata is served at
`/.well-known/oauth-authorization-server` (RFC 8414 §3) and lists the existing authorize and token endpoints, `S256` only,
`code` only, `authorization_code` and `refresh_token`, `none` as the client authentication method, the `mcp` and
`offline_access` scopes, `client_id_metadata_document_supported` and, when allowed, the registration endpoint.

### 5.3 Registering a client

Three ways, in the specification's order of preference:

1. **A client an administrator registered** (Organization › Apps), as before. Always works while `signIn` is on.
2. **A metadata document** (`registerMetadata`): the client id is an `https` URL with a path; the server reads it under the
   webhook rules, requires `client_id` in the document to equal the URL, takes `client_name` and `redirect_uris`, keeps the
   result as a client of kind `metadata`, and reads it again after one hour (`DocumentLifetime`).
3. **Dynamic registration** (`registerDynamic`): `POST /sharing/rest/oauth2/register` (RFC 7591), a public client with the
   authorization code grant only; `https` or loopback redirects only.

Both self-made kinds are held to the same limits, because a client id on an anonymous `authorize` request makes this server
fetch an address and keep a row: 60 registrations or fetches per address per hour (one limiter), at most 20 live clients per
address (`oauth_app.registered_from`) inside the 500 per kind and organisation, a document that could not be read is not asked for
again for five minutes, and a client nobody is signed in through (no live refresh token, no recent code) is swept after one hour.
A client's name is stripped of control characters and of format characters (bidirectional overrides, zero-width), and cut to 100;
the sign-in page shows the redirect host in punycode beside its Unicode form when they differ.

A self-made client never overwrites a registered app of the same id, and a registered app is never refreshed from a document.

### 5.4 The token is for this endpoint and nothing else (MCP authorization §Token Audience Binding and Validation)

The authorize request must carry `resource` naming this server's `/mcp` (RFC 8707; trailing slash tolerated, default port
equal to none; a query or fragment never matches), the same one is required at the token endpoint and at refresh, and the
resource is kept with the code and the refresh token. A session issued this way carries scope `arcgis` as every OAuth session
does **and** audience `mcp` (migration 152, `session.audience`). An audience-`mcp` session is accepted by `/mcp` and by the
requests a tool runs in process (flagged in `HttpContext.Items`); every other route refuses it. The scope is kept on purpose: a
node that does not know audiences (a rolling upgrade's older one) still keeps such a token off `/admin`.

### 5.5 What a connector can do

It acts as the member who signed in, through the REST surface, as ADR-341 §5.4 has it. **The administration tier is not
offered to a connector** and its tools answer as for a member without the privilege: the administration API refuses OAuth
sessions (ADR-015 §4, ADR-076), and this ADR does not change that ([D-641](../architecture-debt.md)). Read and, where an
administrator turned it on, edit tools work.

**Amended 2026-12-27 — the form tools' four requests.** The edit tier grew forms, web maps and dashboards with ADR-345, and a
form's routes sit under `/admin` by history: `create_form` and `update_form` were offered to a connector and refused by the
address every time (seen when ChatGPT's desktop app signed in, ADR-345 condition 2). A connector's session now opens exactly
`POST /admin/forms`, `GET /admin/forms/{id}`, `PUT /admin/forms/{id}/model` and `POST /admin/forms/{id}/publish`, and only when
a tool makes the request in process (`McpPipeline.IsAnEditToolsRequest`). The same token sent to those addresses from outside is
refused as before, everything else under `/admin` stays closed inside a tool too, a form's sharing included, and the member's
own privileges are checked by the route. The sign-in page said a connector could change *features and attachments* and did not
name the items it can make; it now does, publishing a form included. ~~**INFERRED**~~ Confirmed by the owner 2026-12-30: that *a connector
gets the edit tier but never administration* (§5.10 (b)) means the form tools too. The alternative is to stop offering them to
a connector.

**Corrected 2026-12-27 — the administration tier was not closed.** This section says it is not offered to a connector. It was:
`share_item` and `delete_item` were listed, and because they go through the portal's routes rather than `/admin`, a connector's
session opened them. Where an administrator had both *Offer administration tools* and *Let remote connectors sign in* on, a
connector could share the member's items, publicly too, and delete them, permanently too, within that member's own rights. Every
release from v2.0.1 to v2.0.23 carries it; until the next one, turning *Offer administration tools* off closes it. The
tier is now neither listed to a connector nor run for it (`McpCaller.Connector`), whatever address a tool uses.

### 5.6 Flow rules taken from the specifications

PKCE `S256` required (plain and absent refused); redirect compared exactly, except a loopback host (`127.0.0.1`, `[::1]`,
`localhost`) may vary its port (RFC 8252 §7.3); a code lasts five minutes and is single-use (a replay revokes what it
produced); access tokens last thirty minutes; a refresh token lasts fourteen days and is **rotated on every use** for a public
client (OAuth 2.1 §4.3.1), the rotation being one atomic statement so two racing refreshes cannot both win. **A rotation does not
extend the sign-in:** the new token ends when the first of the chain would have. **Reuse is detected:** presenting a refresh token
that was rotated more than ten seconds before revokes every refresh token of the same sign-in (`from_code_hash`); inside ten
seconds it is taken for a retry after a lost response and only refused. ~~Access tokens already issued live out their thirty minutes.~~ *(Amended 2026-12-12, [D-645](../architecture-debt.md): since migration 154 an access token names the sign-in it came from (`session.oauth_code_hash`), so a replay revokes the sign-in's access tokens in the same statement as its refresh tokens, and a replayed authorization code does too. A token issued by a node older than 154 is not tied and still lives out its thirty minutes.)*
The sign-in form's POST re-runs the authorize checks (S256, `resource`, the switches), so a tampered form cannot drop them. Errors at the token
endpoint for an MCP client are RFC 6749 §5.2's flat `{"error","error_description"}`, which MCP client libraries read; ArcGIS
apps keep ArcGIS's nested body.

### 5.7 Audit

Registration, a metadata read, an authorization, a token issue, a refresh and a refusal are each an audit row, with the client
and never a token.

### 5.8 Studio

Organization › General › *AI clients (MCP)* ([ADR-341](ADR-341-an-ai-client-reaches-graticula-over-mcp.md) §5.7) gains *Let
remote connectors sign in* and, under it, *Let a connector register itself* and *Let a connector be a web address*, each
saved on change with the card's existing busy guard and `aria-live` line, and the app list says where each app came from.

### 5.11 The browsing-session exchange widens nothing (found in review, 2026-12-11)

`POST /rest/auth/session` takes the `gis-session` cookie and mints a new, unscoped session; its gate is `Sec-Fetch-Site: same-origin`,
which only a browser promises. A connector's `mcp`-audience token sent as that cookie therefore came back as a full native session
that opens `/admin`, which would have defeated §5.5 and the consent text. The exchange now refuses (401) any session that has a
scope or an audience; a session from the console's own sign-in has neither and exchanges as before.
**The same escalation existed for ArcGIS-scoped tokens (`generateToken`, OAuth apps) in v2.0.0 and every earlier release** and is
repaired by the same line ([ADR-015](ADR-015-authentication.md) §4). Conformance tests: a connector's token and a `generateToken`
token are each refused, a browsing session still exchanges.

### 5.9 The 2026-07-28 revision

**Not done here.** [D-634](../architecture-debt.md) stands as ADR-341 recorded it; this ADR neither narrows nor widens it.

### 5.10 ~~INFERRED — for the owner to confirm~~ Confirmed by the owner 2026-12-11

*"Hepsi uygun"* — (a) to (h) below, as written, including (b): the owner also closed D-641 by deciding a connector never administers.

- **(a)** The three switches default off, and `signIn` is separate from the existing "MCP on" switch.
- **(b)** A connector gets the read and edit tiers but never administration (§5.5), not administration through an
  OAuth session.
- **(c)** The limits of §5.3: 500 self-made clients per kind, 60 registrations per address per hour, ~~a day's life for an unused
  one~~ an hour's life for an unused one (since the review, (h)), one hour for a document, 100 characters for a name.
- **(d)** Token lifetimes: 30 minutes and 14 days, as the existing server has them, and `offline_access` is what asks for a
  refresh token.
- **(e)** *(Reversed 2026-12-11 by owner decision, [ADR-344](ADR-344-mcp-catalogs-and-the-gis-tools-behind-them.md) §5.4: a client id is unique per organisation, so each organisation's members connect their own claude.ai.)* ~~A metadata client belongs to the organisation that first read it, because `oauth_app.client_id` is globally unique
  ([D-642](../architecture-debt.md)).~~
- **(f)** `resource` is *required*, not merely honoured: a client that omits it is refused (the specification says a client
  MUST send it; a lenient server would issue a token with no audience).
- **(g)** A token a user is handed by hand has no audience and keeps working as ADR-341 has it
  ([D-643](../architecture-debt.md)).
- **(h)** Review limits: 20 live self-made clients per address, one hour for an unused one, five minutes of memory for a failed
  document, ten seconds of grace for a rotated refresh token, and revoking the whole sign-in on a replay after it.

## 6. Consequences

**Positive.** claude.ai and Claude Code can reach a deployment by their own sign-in; no token is pasted and the member's
password never reaches the client; a connector is revocable by removing the app; one authorization server remains.

**Negative.**

- A deployment that turns on registration accepts requests from clients nobody vetted. The consent page, the caps and
  the off default are the mitigation; the member who agrees is the control.
- A connector cannot administer (§5.5, D-641).
- During a rolling upgrade an older node reads an audience-`mcp` session as a plain ArcGIS session
  ([D-644](../architecture-debt.md)): it refuses `/admin`, but would answer an ArcGIS route. Turn sign-in on after every node
  is upgraded.
- A replayed refresh token revokes the sign-in's refresh tokens, but not the access tokens already issued, which live out
  thirty minutes ([D-645](../architecture-debt.md)).

**State.** Migration 152 (`ARemoteAiClientSignsInV152`, an expand step): `oauth_app.kind` and `fetched_at`, a relaxed client-id
shape for metadata clients, `session.audience`, and `resource` on codes and refresh tokens. No new runtime state beyond the
registration rate counter, an in-memory map bounded by sweeping.

**Ports created.** None.

## 7. Assumptions this decision rests on

- A claude.ai connector begins with an unauthenticated request and a 401 (Anthropic's connector documentation); if it begins
  differently, §5.2 is wrong in the one place it matters.
- RFC 8707 `resource` is sent by every client that follows the 2025-11-25 revision.

## 8. Dependencies

ADR-015, ADR-076, ADR-266 (outbound request rules), ADR-341. No library.

## 9. Revisit triggers

- claude.ai fails to complete the flow against a deployment (condition 2): the failure is the specification's reading, and
  this is reopened.
- Dynamic registration is abused on a deployment that turned it on: the caps change or the switch is removed.
- The MCP authorization specification changes its client registration order or the audience rules.

## 10. Dissent

**The administration tier.** A connector that can edit but cannot administer is a smaller product than ADR-341 offers a
stdio client. The choice keeps the one rule that a password session is required for `/admin` (ADR-015 §4) rather than
making an exception for a client whose behaviour a member cannot see; it is a choice, and D-641 is the row that says so.

## Conditions

1. **Driven end to end.** The conformance flow of §4 passes against a fixture. **DISCHARGED 2026-12-11**:
   `McpAuthorizationConformanceTests`, four tests, pass against the fixture on port 18740.
2. **A real client completes it.** Claude Code (or claude.ai's connector) signs a member in on a deployment with the switch on
   and calls a tool. **PARTLY DISCHARGED 2026-12-27**: ChatGPT's
   desktop app signed a member in on the dev server (discovery from the 401, self-registration, the sign-in page, PKCE, the
   loopback return) and made and published a form with the token. The run found the form tools refused and the sharing and
   deleting tools open (§5.5). **Remaining:** the same with Claude Code or claude.ai. Claude Code was driven as far as discovery (§4) and reported *Needs authentication*; the
   interactive browser step was not run, and claude.ai was not tried against a deployment reachable from the internet.
   **DISCHARGED 2026-12-31.** Claude Code 2.1.295 completed it on the development server: `claude mcp login` found the
   authorization server from the `401`, registered itself, showed the page naming it and what it may do, and a member
   signed in and was sent back to Claude Code's own loopback address with the code; it then reported *Connected* with 25
   tools, and a Claude Code session called `list_services` nine times and answered with the member's 29 feature services.
   The credentials and the registration in Claude Code were removed after.
3. **Registered apps still work as before.** The existing ArcGIS OAuth tests pass unchanged. **DISCHARGED 2026-12-11**: the
   Host and Platform.Postgres suites pass but for failures that were environmental (`53300 too many clients`, no previous
   host, no PostgreSQL binaries), named in the branch's report.
4. **Studio's switches reviewed** by the ux-designer agent at 390, 320 and desktop widths. **DISCHARGED 2026-12-11**: the first review's findings regrouped and reworded the AI clients card (commit 56583433, [D-645](../architecture-debt.md)); the re-check passed it as shippable with two minor fixes, both applied (the Copy button's minimum width, and spacing and type size below 600px). Measured after them: the return-address field shows the whole address at desktop width and is clipped at 390 (286 of 297 px) and 320; accepted, since Copy copies the whole address and the page does not scroll sideways.
5. **The 2026-07-28 revision** — [D-634](../architecture-debt.md). **DISCHARGED 2026-12-11** with ADR-341 condition 4, which records how. A connector's sign-in is the same in both eras: the protected-resource metadata and the challenge do not depend on the revision.
6. **The administration tier through a connector** — [D-641](../architecture-debt.md). *(Deferred with its decision 2026-12-11: the owner decided a connector never administers, so there is nothing to build.)*
