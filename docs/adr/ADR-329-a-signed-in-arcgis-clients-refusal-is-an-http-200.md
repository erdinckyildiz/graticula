# ADR-329 — A signed-in ArcGIS client's refusal is an HTTP 200 with the code in the body

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` that ArcGIS answers its refusals with HTTP 200 · `MEDIUM` for drawing the line at the `X-Esri-Authorization` header |
| **Decided** | 2026-12-10 |
| **Answers** | [D-563](../architecture-debt.md) |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

The ArcGIS API for Python, signed in with a password, sends its token on every request in `X-Esri-Authorization`, and
when an answer's HTTP status is anywhere from 400 to 499 it sends the same request again **without the header**
([ADR-325](ADR-325-a-raster-function-chain-is-saved-as-a-new-image-service.md) §4, observed on the wire). This server
answers most refusals with the HTTP status that matches the code in the body. So a signed-in member's refusal was
followed by an anonymous copy of the request, refused for having no identity, and the member was shown that second
answer. ADR-325 §5.13 repaired GenerateRaster's submissions alone; D-563 recorded the rest.

Measured 2026-12-10 against the local fixture with `arcgis` 2.4.3, every request logged at `HTTPAdapter.send`
(`D:\temp\dsv-probe\probe563.py`, not in the repository), **before** this decision:

| What the script did | Requests | What the member was told |
|---|---|---|
| `gis.content.get` of an id that names nothing | 400 with token, then **403 without** | *You do not have permissions to access this resource* |
| `gis.users.get` of an unknown name | 400, then 400 without | (None — right by accident) |
| an unknown portal address | 404, then 404 without | the right sentence, after a wasted request |
| an item `update` the member may not make | 400, then 400 without | ***User does not exist or is inaccessible*** |
| a FeatureServer `query` with a bad `where` | 400, then 400 without | the right sentence, after a wasted request |
| a FeatureServer that does not exist | 404, then **401 without** | ***Token Required*** |
| a Spatial Analysis `submitJob` with a bad layer | 400, then **401 without** | ***Sign in to run an analysis*** |
| an unknown analysis task | 404, then 404 without | the right sentence, after a wasted request |
| `addToDefinition` with bad JSON | 400, then **401 without** | ***you are not signed in*** |

`applyEdits` was not among them: a refused edit is already an HTTP 200 with the error per feature.

## 2. Alternatives considered

### Alternative A — Every refusal on the ArcGIS faces is HTTP 200, for every caller

What ArcGIS does (§4).

**Argument for.** Exact compatibility, one rule, nothing to explain.

**Argument against.** It changes what an anonymous caller is told, which is where the statuses carry decisions this
repository has already taken: the Maps SDK's sign-in prompt reads the anonymous 403 `GWM_0003`
([ADR-321](ADR-321-experience-builder-developer-edition-signs-in-to-this-portal.md) §5.5) and the 499 *Token
Required* on `/rest/services`; monitors watch 4xx. And Studio — this server's own client — reads `response.ok` in
`api()` and in every screen built on it, so for a signed-in Studio every refusal would read as a success. That is a
rewrite of the browser client before it is a change of status.

### Alternative B — Each handler on the ArcGIS faces answers its signed-in refusals with 200

The way ADR-325 §5.13 did it for GenerateRaster.

**Argument for.** Each decision is local and visible where the refusal is written.

**Argument against.** There are dozens of `RefuseAsync`, `PortalError`, `Unknown` and `ItemRefused` helpers across the
host, and the next one written will not know. *What else carries this?* has no finite answer here. And it would still
break Studio's `response.ok` on every route Studio shares with the ArcGIS faces.

### Alternative C (chosen) — One middleware: a 4xx JSON answer to a caller signed in by `X-Esri-Authorization` is sent with HTTP 200

**Argument for.** It is exactly the shape of the defect — the client that drops the header is the client that sent
it — and nothing else moves: anonymous callers, Studio (`Authorization: Bearer`), cookie sessions and `token=` keep
every status. One place, after authentication, so no handler has to remember it. ArcGIS answers these clients with
200 anyway, so a client written for ArcGIS is written for it.

**Argument against.** See §3.

### Alternative D — Leave it, and document the client's behaviour

**Argument for.** Nothing changes for anyone.

**Argument against.** The member is told to check their credentials when the cause is a bad parameter. That is the
failure the debt describes, left standing.

## 3. Counterarguments to the preferred option

**The line is drawn at a header, not at a client or a face.** A client that sends `X-Esri-Authorization` and reads
HTTP statuses rather than bodies would now see success for a refusal. No such client is known — every Esri client
measured here parses `error` out of a 200, because ArcGIS sends it so — but it is a bet on clients we have not all
measured. The bet is the same one ArcGIS's own behaviour makes for them.

**Two callers can now get two statuses for one refusal.** A signed-in member by `X-Esri-Authorization` reads 200, the
same member by `Authorization: Bearer` reads 400. The body is identical, and that is what both are told to read.

**A monitor counting 4xx no longer sees these refusals.** True for this one class of caller, and it is the class
ArcGIS hides them from too.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| ArcGIS's portal answers its refusals with HTTP 200 | `GET https://www.arcgis.com/sharing/rest/content/items/000…0?f=json` → **200** `{"error":{"code":400,"messageCode":"CONT_0001","message":"Item does not exist or is inaccessible."}}`; an unknown user → 200, code 400 `COM_0018`; an unknown address → 200, code 400 `GWM_0002` *Invalid URL*; an anonymous `addItem` → **200**, code 403 `GWM_0003`; `portals/self` with a bad token → 200, code 498 | measured 2026-12-10, anonymous, `curl` |
| ArcGIS Server answers its refusals with HTTP 200 | on `sampleserver6.arcgisonline.com` (10.91): a `query` with a bad `where` → 200, code 400; a service that does not exist → 200, code 404; `applyEdits` with no edits → 200, code 500; `deleteFeatures` with no criteria → 200, code 500; an unknown job → 200, code 400; an unknown GP task → 200, code 400 *Invalid URL*; a bad token → 200, code 498 | measured 2026-12-10, anonymous, `curl` |
| The Python API resends any 4xx without its token | each refused request in §1 followed by the same request with no `X-Esri-Authorization` | observed 2026-12-10 on the wire (and ADR-325 §4) |
| After this decision, each refusal is one request and the member reads its real reason | the same nine cases: every answer **200 with the token, no second request**; the item update now says *Item does not exist or is inaccessible*, the analysis *'not json' is not a layer of this server*, `addToDefinition` *'addToDefinition' is not valid JSON*, the unknown service *No service 'no_such_d563' is visible to you* | observed 2026-12-10, `D:\temp\dsv-probe\after.txt` |
| Studio and anonymous callers are unchanged | `ASignedInArcGisRefusalIsAnAnswerTests`: the same refusals by `Authorization: Bearer` keep their 4xx; an anonymous read of an unknown item keeps 403 `GWM_0003`; an anonymous `applyEdits` keeps its 4xx; a forged `X-Esri-Authorization` keeps 498 | conformance, 2026-12-10 |

## 5. Decision

**A response with an HTTP status from 400 to 499 and a JSON body is sent with HTTP 200 — the body, and its `error.code`,
unchanged — when the request carried `X-Esri-Authorization`, its caller is signed in, and its path is on an ArcGIS JSON
face**: `/sharing/rest` except `/sharing/rest/oauth2` (RFC 6749 sends its errors as 400) and `generateToken`;
`/rest/services` except the faces under it that refuse in their own vocabulary
([ADR-049](ADR-049-a-face-refuses-in-its-own-vocabulary.md): `WMSServer`, `WFSServer`, `WCSServer`, `WMTS`, `KmlServer`)
and tile requests (`/tile/`, `/tiles/`); and `/rest/admin/services`. It is one middleware (`SignedInRefusals`), after
authentication and before every handler, changing the status as the headers are sent. **It decides nothing about
authorization**: a request with no identity — including the client's own resend, and a header naming no session — is
refused exactly as before, and nothing it could not write before is written.

### 5.1 INFERRED — for the owner to confirm

- **(a)** That ArcGIS answers a **signed-in** caller's refusal with 200 as it answers an anonymous one: §4 measured
  anonymous requests only, on ArcGIS Online and a public ArcGIS Server; no signed-in ArcGIS was asked.
- **(b)** Drawing the line at `X-Esri-Authorization` rather than at every signed-in caller (§2 A), to keep Studio's
  `response.ok` and every status a token in the query or a cookie already had.
- **(c)** The exclusions: OAuth 2.0 and `generateToken`, the OGC faces under `/rest/services`, and tiles.

## 6. Consequences

**Positive.** A script written with the ArcGIS API for Python reads why it was refused, in one request, on every
ArcGIS face — the portal's item and user operations, the Spatial Analysis Service and the toolboxes that share its
refusal, FeatureServer, the hosted service admin and addresses that do not exist. GenerateRaster's own repair
(ADR-325 §5.13) becomes a case of this rule rather than an exception.

**Negative.** Two statuses for one refusal, by credential channel (§3); a 4xx-counting monitor misses these. A handler
that answers a 4xx with a JSON body that is *not* an error envelope would have it sent as 200 to this caller — none is
known; `ASignedInArcGisRefusalIsAnAnswerTests` checks that the 200 carries an `error`.

**State.** None. **Ports created.** None.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | A client sending `X-Esri-Authorization` reads `error` from a 200, as ArcGIS's answers require | Observed for the ArcGIS API for Python; untested for others |

## 8. Dependencies

**Depends on:** [ADR-015](ADR-015-authentication.md) (who is signed in), [ADR-049](ADR-049-a-face-refuses-in-its-own-vocabulary.md),
[ADR-321](ADR-321-experience-builder-developer-edition-signs-in-to-this-portal.md) §5.5,
[ADR-325](ADR-325-a-raster-function-chain-is-saved-as-a-new-image-service.md) §5.13.

**Depended on by:** none yet.

## 9. Revisit triggers

- A real ArcGIS Enterprise answers a signed-in caller's refusal with a 4xx status (§5.1 a).
- A client sending `X-Esri-Authorization` is seen to treat a 200 with `error` as a success.
- Studio, or another client of ours, starts sending `X-Esri-Authorization`.

## 10. Dissent

**The honest alternative was A.** Compatibility with ArcGIS is the product's promise and ArcGIS does not vary by
header. Choosing C keeps this server's 4xx statuses — which its own operators and its own browser client read — for
everyone but the one client that is harmed by them, and that is a decision to stay half-compatible on purpose.

## Conditions

1. **Proved with the real client.** The ArcGIS API for Python, signed in to a fixture, is refused for a reason on the
   portal, FeatureServer, the Spatial Analysis Service and the service admin, and each refusal is one request whose
   reason the script reads. **DISCHARGED 2026-12-10**: §4, nine cases, `arcgis` 2.4.3, no request without the token.
2. **Tested.** A conformance test for the 200 with the header, the 4xx without it, the anonymous 403 `GWM_0003` and a
   forged header's 498. **DISCHARGED 2026-12-10**: `ASignedInArcGisRefusalIsAnAnswerTests`, 2 of 2 against the local
   fixture.
3. **Measured on ArcGIS.** The status a signed-in ArcGIS Enterprise gives a refused item update and a refused
   `submitJob`, recorded in §4 (§5.1 a). Needs a real ArcGIS Enterprise account.
