# ADR-321 — Experience Builder Developer Edition signs in to this portal

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — every request below was made by Developer Edition 1.17 itself against a fixture and read from the browser's network log; which of them the server must answer, and how, is partly this ADR's inference from Esri's install guide (§5.6) |
| **Decided** | 2026-11-24, by owner decision. Asked how band 2's Experience Builder item should be met, the owner answered *"Developer Edition'ı portala karşı çalıştır"* — run the Developer Edition against the portal: Esri's own builder, downloaded and installed by the customer, pointed at Graticula as its portal. **That the Developer Edition is the path, and that Graticula is fixed on the server side rather than the builder changed, is the owner's. Which requests are answered and how, and every point marked INFERRED (§5.6), is this ADR's.** |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

[ADR-264](ADR-264-an-app-or-a-link-is-an-item-and-an-item-keeps-resources.md) keeps a *Web Experience* item and its
resources, and §3.3 says what that means: **kept, not run**. ArcGIS Online and ArcGIS Enterprise run Experience Builder
as an app hosted inside the portal; that app is Esri's, it is not downloadable, and this server has no copy of it. The
[Enterprise 12.2 comparison](../research/enterprise-12-2-gap.md) lists *"Dashboards, Experience Builder … Stored, not
run"* as band 2's third group.

Esri ships a second Experience Builder: the **Developer Edition**, a zip a customer downloads from Esri, unpacks and
starts with Node on their own machine. Its install guide says it *"requires a `Client ID` to connect to ArcGIS Online
or ArcGIS Enterprise"*, that the client ID is made by registering an application in the portal with the redirect URL
`https://localhost:3001/`, and that the builder then asks for *"your portal URL and the Client ID"* —
[Install the developer edition](https://developers.arcgis.com/experience-builder/guide/install-guide/), read
2026-11-24. Nothing in that sentence requires the portal to be Esri's. If Graticula answers the portal requests the
Developer Edition makes, a customer has Experience Builder against Graticula without Graticula containing any of it.

**What this ADR is not.** Graticula does not ship, redistribute, vendor or commit any part of the Developer Edition; the
customer downloads it from Esri under Esri's terms. Its sources were not read (CLAUDE.md §5, the clean-room rule):
everything below comes from running it, its on-screen messages, its HTTP traffic against a fixture, and Esri's public
pages.

## 2. Alternatives considered

### Alternative A — Run the Developer Edition against this portal *(chosen, by owner decision)*

**Argument for.** The builder is Esri's, so an experience built with it *is* an Experience Builder experience — the
same widgets, the same config, the same published app — and the work on this side is the portal REST it calls, which
this server already mostly answers for Pro, the Maps SDK and Field Maps. Every fix is a fix to the ArcGIS surface, not a
feature only this client uses.

**Argument against.** It is a developer tool: Node on a machine, a self-signed certificate, a builder at
`https://localhost:3001/`. A GIS analyst used to *Content › Create app › Experience Builder* in Portal gets a terminal.
And it is Esri's, versioned by Esri: a later release may call something this server does not answer.

### Alternative B — Our own experience runtime that reads Web Experience JSON (as ADR-320 does for Dashboards)

**Argument for.** In Studio, no install, the same path Dashboards took.

**Argument against.** Experience Builder's config is a page-layout engine with some seventy widgets, each with its own
config schema; deriving it by observation to the point of drawing a real experience is an order of magnitude more than
Dashboards' twenty-odd widget types. The owner did not choose it.

### Alternative C — Keep *kept, not run*

**Argument against.** It is band 2's gap, and the owner has decided.

## 3. Counterarguments to the preferred option

- **"It only works on the developer's machine."** True of the builder. Not of what it makes: §5.4 measures that the
  published experience is served by the Developer Edition's own server and, downloaded, by any static web server the
  customer runs — and either signs its viewers in to Graticula.
- **"Publishing does not create a portal item, so ADR-264's Web Experience store is not used."** Measured, and correct
  (§4, §5.4). The Developer Edition keeps its experiences on its own server (`info.json` says `"isLocalApp": true`); a
  Web Experience item only comes from the hosted builder, which is out of scope. The brief this work started from
  assumed otherwise; the measurement wins. Who may *see* a Developer Edition experience is therefore decided by who may
  read the web maps and layers it uses — which is the portal's sharing, and is what §5.5 tests.
- **"Turning on `supportsOAuth` was gated on ArcGIS Pro (ADR-076 condition 3)."** It still is. The Developer Edition
  hides its client-ID field unless `portals/self` says `supportsOAuth: true`, so a deployment that wants it turns on
  `Graticula:AdvertiseOAuth`, which already exists for exactly this trial. The default does not change here (§5.3).

## 4. Evidence

Developer Edition **1.17.0** (build 601), started with its own `npm start -- --port 3100 --https_port 3101` from a
copy of the customer's install, driven in headless Chrome through its own UI, against a fixture of this branch over
HTTPS (Kestrel's development certificate, ignored by the browser). Every request to the fixture was logged with its
status and, for failures, its body.

| # | Request the Developer Edition made | Answer before | What it needed | Fixed by |
|---|---|---|---|---|
| 1 | `GET /sharing/rest/portals/self?f=json` (portal URL typed) | 200, `supportsOAuth: false` | The builder shows its *Client ID* field only when `supportsOAuth` is true; without it *Sign in* does nothing | `Graticula:AdvertiseOAuth=true`, documented (§5.3) |
| 2 | `GET /sharing/rest/generateToken?f=json` (no credentials) | 400 `'username' and 'password' are required.` | Nothing — a probe for web-tier sign-in; an error is the answer for a portal that has none | — |
| 3 | `GET /sharing/rest/oauth2/authorize?client_id=…&redirect_uri=https://localhost:3101/jimu-core/oauth-callback.html?…&code_challenge_method=S256…` | 400 *not registered to receive sign-ins at …* | The redirect is **below** the registered `https://localhost:3101/`, which is what Esri's guide tells a customer to register | §5.1 |
| 4 | `POST /sharing/rest/oauth2/signin` → 302 to the callback, `POST /sharing/rest/oauth2/token` (PKCE) | 302, 200 | — | — |
| 5 | `GET /sharing/rest?f=json`, `GET /sharing/rest/community/self`, `GET /sharing/rest/portals/self?token=…` | 200 | — | — |
| 6 | `POST /sharing/rest/oauth2/validateAppAccess?client_id=experienceBuilder` | 200 with `{"error":{"code":400,…"client_id names no app registered here."}}` | `{"valid": true}` — the builder otherwise says *"Experience Builder Developer Edition requires an ArcGIS organization account with a user type that includes privileges to create content"* and stops | §5.2 |
| 7 | `GET /sharing/rest/content/users/{me}` | 200 | — | — |
| 8 | `POST /sharing/rest/oauth2/platformSelf?f=json` | 404 | Nothing visible: the builder carries on with its own token | — (§5.6 d) |
| 9 | `POST /sharing/rest/oauth2/exchangeToken` (`client_id`, `token`) | 404 | Nothing visible: the console says *"Failed exchanging token. Using default token from user session."* | — (§5.6 d) |
| 10 | `POST /sharing/rest/community/users/{me}/resources/` | 404 | Nothing visible so far | — (§5.6 d) |
| 11 | `GET /sharing/rest/search?q=((type:"Web Map")) AND owner:{me} …` and `orgid:` / `"Web Scene"` variants | 200 | — | — |
| 12 | `GET /sharing/rest/content/items/{webmap}`, `…/data`, the layer's item and data, `…/FeatureServer?f=json`, `/0?f=json` | 200 | — | — |
| 13 | `…/FeatureServer/0/query` with `f=pbf` tiles, `returnCountOnly`, `outStatistics` (avg), `resultRecordCount=50` (the Table widget) | 200 | — | — |
| 14 | `…/VectorTileServer?f=json`, `resources/styles/root.json`, sprites, `tilemap`, tiles | 200 / 204 | — | — |
| 15 | Anonymous `GET /sharing/rest/content/items/{private webmap}?f=json` from the published experience | 400 *Item does not exist or is inaccessible.* | The Maps SDK asks its viewer to sign in only for an answer that says sign-in would help; with 400 it draws *"Creating map failed."* With 403 `GWM_0003` it shows *"Please sign in to https://…"* | §5.5 |
| 16 | The published experience's sign-in: `GET /sharing/oauth2/authorize?…&redirect_uri=https://localhost:3101/jimu-arcgis/oauth-callback.html` in a popup; from the downloaded app, `…redirect_uri=http://localhost:8765/cdn/2/jimu-arcgis/oauth-callback.html` | 400 before §5.1 | A page below the registered folder, as row 3 | §5.1 |

**Save** wrote nothing to the portal. **Publish** wrote nothing to the portal either: the experience is the builder
server's `public/apps/<n>/` folder, whose `info.json` names `"portalUrl"`, `"type": "Web Experience"`,
`"status: Published"` and `"isLocalApp": true`. Esri's deployment page agrees: *"The experiences you create with
developer edition of ArcGIS Experience Builder can be downloaded and hosted on a web server"* and *"You must publish
the application before you are able to download it"* —
[Experience deployment](https://developers.arcgis.com/experience-builder/guide/experience-deployment/).

After the fixes, the walk was repeated from an empty browser profile with the app registered **only** as
`https://localhost:3101/` — what Esri's guide says — and every row above answered as its last column says.

CORS needed nothing: every response to `https://localhost:3101` carried its origin back with credentials (ADR-072 §5a,
Q-169), preflights included.

## 5. Decision

Graticula is a portal the Experience Builder Developer Edition signs in to, builds against and serves its published
experiences' data from. The customer downloads the Developer Edition from Esri; an administrator registers it under
*Organization › Settings › Security › Apps* with the redirect address Esri's guide names; the deployment turns on
`Graticula:AdvertiseOAuth`. The server changes are four, each additive:

### 5.1 A registered `https` address ending in `/` admits addresses below it

Esri's guide registers `https://localhost:3001/` and the builder then sends
`https://localhost:3001/jimu-core/oauth-callback.html?…`; a published experience sends its own page. A portal that
followed the guide and refused that would refuse every customer who followed Esri's instructions. So a registered
redirect that is an absolute `https://` (or loopback `http://`) URL **whose path ends in `/`** also admits a requested
redirect with the same scheme, host and port whose path continues below it, query included. Refused regardless: a
fragment; a path with a `.` or `..` segment, or with `%2e`, `%2f` or `%5c` in it, or a backslash — the traversal
ADR-076 §3.1a's comment warned a prefix match would let through; and a registered address without the trailing slash
keeps its exact match, so `https://app.example/cb` does not admit `https://app.example/cbx` or `/cb/x`. **INFERRED**
(§5.6 a).

### 5.2 `validateAppAccess` for `experienceBuilder` is valid for every member

The builder asks whether the signed-in member may use the app whose client ID is `experienceBuilder` — the name of
Experience Builder in an ArcGIS portal, not the customer's registration. This server has no per-app access list and no
view-only user type (ADR-076's `validateAppAccess`), so the true answer is the one it gives every registered app:
`{"valid": true, "viewOnlyUserTypeApp": false}`. Answered for that one client ID without a row in the app register,
because nobody can sign in through it — it has no redirect — and an administrator should not have to register a name
they never chose. An unknown client ID is still refused. **INFERRED** (§5.6 b).

### 5.3 `supportsOAuth` stays a deployment's setting

ADR-076 condition 3 gates turning `supportsOAuth` on for every deployment on ArcGIS Pro signing in through its window.
The Developer Edition is the second client that reads the flag, and it reads it the other way: without it there is no
way to give it a client ID. `Graticula:AdvertiseOAuth=true` (existing) turns it on; `docs/deployment.md` says so where
the Developer Edition is set up. Not changed here: that is ADR-076's.

### 5.4 Where a published experience is served from — measured

Both work: the Developer Edition's own server at `https://localhost:3001/experience/<n>/`, and the zip its *Download*
writes (*⋯ › Download › OK*, which the builder's server writes to its `temp` folder and the browser saves), unpacked
onto any static web server, with the hosting address registered as a second app here and its `clientId` set in
`cdn/<n>/config.json` as Esri's deployment page says. Measured: the zip served by Python's `http.server` on
`http://localhost:8765/`, a second app registered with that address, signed a group member in through a popup and drew
the map, the statistic and the table from this server. A Developer Edition
experience is **not** a portal item; ADR-264's Web Experience store is what the hosted builder writes, and keeps working
for experiences moved from Portal or ArcGIS Online.

### 5.5 An anonymous caller is told sign-in would help

An anonymous `GET /sharing/rest/content/items/{id}` (and `…/data`) for an item it may not read answers
`{"error":{"code":403,"messageCode":"GWM_0003","message":"You do not have permissions to access this resource or perform
this operation.","details":[]}}` instead of 400 — **for an id that names nothing as well**, so an anonymous caller
still cannot tell a private item from a missing one (the rule `ItemAsync` keeps). A signed-in caller's answer is
unchanged: 400 *Item does not exist or is inaccessible*, because signing in again would not help them. **INFERRED**
(§5.6 c).

*What else carries this?* The item's other addresses (`…/resources`, `…/info/thumbnail`, comments, related items)
keep their answers: a client reaches them only after reading the item, which is where it is now asked to sign in.
Service URLs (`/rest/services/…`) already answer an anonymous caller 499 *Token Required* for a service it may not
see, which the Maps SDK treats the same way.

### 5.6 INFERRED — for the owner to confirm

**Confirmed by the owner 2026-12-08**, as a whole, in answer to a question that named the frame-free embed, the dashboard's own theme winning, the Arcade-expression placeholder and the requests left unanswered: *"Onaylıyorum"*. The items below stand as decided; the text that marks them `INFERRED` is kept as the record of how each was reached.

- **(a)** Sub-path redirects (§5.1). Esri's REST reference says only that the redirect *"must match one of the URIs
  specified during app registration"* ([Authorize](https://developers.arcgis.com/rest/users-groups-and-items/authorize/)).
  That the match admits a path below a registered one is inferred from Esri's own install guide registering
  `https://localhost:3001/` for a builder that is then measured to send a deeper path. The safeguards are this ADR's.
- **(b)** `experienceBuilder` answered without a registration (§5.2), from the measured request and the builder's
  on-screen refusal.
- **(c)** The anonymous 403 `GWM_0003` (§5.5): the code ArcGIS portals answer an anonymous read of a private item, as
  seen in public forum threads and the Maps SDK's sign-in behaviour; no public reference page states it. Answering it
  for a missing id too is this ADR's, to keep the existence of private items private.
- **(d)** `platformSelf`, `exchangeToken` and user resources stay unanswered (404) —
  [D-504](../architecture-debt.md). None is in a public reference page,
  and none stopped anything the conditions walk; each is recorded here with what the builder said when it failed.
  *(Superseded 2026-12-10 by §5.7: one of the three is in a public reference page after all.)*

### 5.7 The three requests D-504 left unanswered — 2026-12-10

**User app resources are a documented resource, and are kept.** Esri's REST reference documents
`community/users/{userName}/resources` ([*User App Resources*](https://developers.arcgis.com/rest/users-groups-and-items/user-app-resources/): `userResources` with `key`, `clientId`, `created`, `size` and
`access`), `addResource` (`key`, `file` or `text`, answering `{"success": true}`) and `removeResource` (`key`)
([add user resource](https://developers.arcgis.com/rest/users-groups-and-items/add-user-resource/),
[remove user resource](https://developers.arcgis.com/rest/users-groups-and-items/remove-user-resource/)). They are a member's
files in a table of their own (`user_resource`, migration 151 — 152 on its branch, renumbered at merge), cascading with the member, behind the tenant floor; one file
is read back at `resources/{key}`, as an item's is, and `resources/` with its slash — the builder's request — is the listing.
`PortalEndpoints.UserResources.cs`.

**`platformSelf` and `exchangeToken` are refused in ArcGIS's words.** Neither has a public reference page. Observed on ArcGIS
Online the same day, anonymously: `platformSelf` without ArcGIS Online's own platform cookie answers HTTP 200,
`{"error":{"code":403,"messageCode":"GWM_0003",…}}`, and `exchangeToken` without `client_id` answers HTTP 200, code 400
*client_id not specified*, and with a bad token 498. This server sets no platform cookie, so `platformSelf` always answers the
first; `exchangeToken` answers the second, and with a good token a code-400 refusal saying the session's own token serves every
app — never 498, which would tell a client holding a good token to sign in again. The builder already falls back to the
session's token (*"Using default token from user session"*); it now does so on a refusal it can read rather than a 404.

**INFERRED, for the owner to confirm:**

- **(e)** A member's app resources are read by that member, and by an administrator acting for them, alone: `userappprivate`
  (the default) and `userprivateallapps` are kept and both read so, because this server does not know which app a token was
  issued to; `public` and `allorgusersprivateapp` are refused by name. Another member, and an anonymous caller, are answered
  ArcGIS Online's 403 `GWM_0003` with HTTP 200.
- **(f)** 10 MB for one member's app resources together; the reference names a quota and no size.
- **(g)** `exchangeToken` refused rather than answered with a second token, since its answer's shape is not public.

Not done tonight: the Developer Edition itself was not run against this build; the operations are proved by
`AMemberKeepsAppResourcesTests`.

## Conditions

1. **Sign in.** The Developer Edition, given this server's portal URL and a client ID registered through
   *Security › Apps* with Esri's documented redirect, completes OAuth with PKCE and shows its experiences page.
   **DISCHARGED 2026-11-24** — Developer Edition 1.17 from an empty browser profile, the app registered only as
   `https://localhost:3101/`, `Graticula:AdvertiseOAuth=true`: authorize → this server's page → code → token with
   `code_verifier` → *Experiences* listed (§4 rows 1–7).
2. **Build and save.** An experience with a **Map** widget on a web map stored here and a **Text** widget whose dynamic
   content is a statistic of a hosted layer here (and the template's **Table** widget on the same layer) draws the
   map, the number and the rows from this server, and saves.
   **DISCHARGED 2026-11-24** — template *Foldable*; the Map widget on a web map stored here (basemap a vector tile
   service here, operational layer a hosted layer here), the Text widget's dynamic content `AVERAGE({area_m2})`
   showing 537.5 from an `outStatistics` query, the template's Table widget listing the layer's rows; saved.
3. **Publish and serve.** It publishes, and the published experience opens from the Developer Edition's own server and
   from its downloaded zip on a static web server, drawing from this server.
   **DISCHARGED 2026-11-24** — published; opened at `https://localhost:3101/experience/0/` and from the downloaded zip
   on `http://localhost:8765/` (§5.4). Publishing writes no item here, which is measured and recorded (§3, §4).
4. **Sharing decides who sees it.** Opened by a second member to whom the web map was shared through a group, it signs
   them in and draws; opened anonymously, it draws once the web map is public; opened by a member without access, it
   draws no map.
   **DISCHARGED 2026-11-24** — web map shared with a group: a member of it (`viewer` user type) was asked to sign in,
   signed in through the popup and saw the map and the table, from the builder's server and from the downloaded app; a
   member outside the group signed in and saw *"Creating map failed."*; the web map shared with everyone, a browser
   with no session drew it without a prompt.
5. **Every fix has a test**: §5.1 and §5.2 in OAuth's conformance tests, §5.5 in the portal's.
   **DISCHARGED 2026-11-24** — `OAuthConformanceTests.Experience_Builder_signs_in_below_the_folder_it_was_registered_with`
   and `A_redirect_registered_without_a_slash_admits_no_path_below_it`, `AnAnonymousReaderIsAskedToSignInTests`, and
   `ARedirectBelowARegisteredFolderIsAdmittedTests` (unit, the traversal edges).
6. **The setup is documented** in `docs/deployment.md` for a customer who has never run Node.
   **DISCHARGED 2026-11-24** — [deployment.md section 9](../deployment.md).

## 6. Consequences

**Positive.** A Graticula customer can build Experience Builder experiences on Graticula content with Esri's own
builder, and publish them where they like. The three server changes are ArcGIS behaviour other clients benefit from:
any app registered as Esri's guides say now signs in, and any Maps SDK page now offers sign-in to an anonymous viewer of
a private map.

**Negative.** A terminal, Node and a self-signed certificate for whoever builds. The Developer Edition is versioned by
Esri: 1.17 is what was measured, and the next release may call something new (§9). `supportsOAuth` has to be turned on
by hand. An anonymous client that used to read "does not exist" now reads "no permission" for a missing id.

**State.** None in the catalogue beyond what ADR-076 already keeps: the Developer Edition's registration is an ordinary row in the app register, and nothing is held at runtime. The experiences themselves live on the customer's Developer Edition server or web server, not here.

**Ports created.** None. Nothing of the Developer Edition is linked, shipped or committed.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | Developer Edition releases after 1.17 call the same portal REST | UNVALIDATED — measured on 1.17 only |

## 8. Dependencies

**Depends on:** ADR-072 (cross-origin reads with credentials), ADR-076 (OAuth for registered apps, `supportsOAuth`),
ADR-079 (a web map is a saved document), ADR-264 (Web Experience items, kept)

**Depended on by:** [ADR-361](ADR-361-studio-runs-and-builds-web-experiences.md) (2026-12-16) — a second road to
Experience Builder, Studio's own runtime and builder. This ADR stands: the Developer Edition remains the road to every
widget that runtime does not draw.

## 9. Revisit triggers

- A Developer Edition release that calls something this server does not answer: walk the conditions again on it.
- ADR-076 condition 3 discharged: `supportsOAuth` on by default, and §5.3's setting is no longer needed.
- `platformSelf`, `exchangeToken` or user resources found to matter to a widget or a flow (§5.6 d).
