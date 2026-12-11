# ADR-015 — Authentication

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-08-13 |
| **Answers** | §41 · blocker **B4** · part of security.md §6's *not yet written* |

> **Amended 2026-10-03 by [ADR-144](ADR-144-the-geometry-service-answers-the-js-sdk.md).** A `token` in a form-encoded POST body is read, as the JS SDK sends it past 2,000 characters.

> **Amended 2026-10-07 by [ADR-178](ADR-178-http-basic-on-the-ogc-faces.md), owner decision (Q-163).** On the OGC faces, over HTTPS only, `Authorization: Basic` is read when no token is sent: it goes through the same sign-in and opens a fifteen-minute session scoped like an ArcGIS token, held so the password is checked once per fifteen minutes. Over plain HTTP it is refused with 403.

---

> **Scope note, 2026-08-18 — v1 serves PostGIS only, and the other engines are
> deferred rather than cut.** This decision reasons about several database engines.
> Owner decision: *"Şimdilik postgis ile gideceğiz. Sonra diğer db'ler eklenecek. V1'de
> sadece Postgis olarak kalabiliriz."* — [v1-scope](../v1-scope.md) §3a, which is the one
> place that says what the deferral means.
>
> **The multi-engine reasoning here is kept on purpose**, because it is what the second
> engine will be built from and because deleting it would make it be re-derived later
> from nothing. What it is not is a description of what v1 does. Where a sentence below
> reads as *the server supports Oracle today*, it has been corrected; where it reads as
> *this is how several engines would be supported*, it stands and waits.
>
> [D-27](../architecture-debt.md).

## 1. Context

[security.md](../security.md) §2 designed **authorization** — roles plus
owner-set sharing, delegating to database row-level security where the provider
allows it. It never designed **authentication**, and §6 lists it among the
unwritten.

It is blocker **B4** because identity is upstream of everything user-facing: the
admin API, the publisher role, item ownership, audit, RLS delegation and the
cache key all consume an identity that does not yet exist. Nothing can be
written first and have authentication threaded through later without rewriting
it.

**Two constraints shape this more than any preference.**

### 1a. The identity has to survive into the database

§2's authorization delegates to RLS using transaction-scoped `SET LOCAL ROLE`
(D-01). That means an authenticated principal is not just a token our code
understands — **it must map to a database role name**, deterministically, for
every provider that supports delegation.

This rules out identity models that are purely opaque or purely claims-shaped.
Whatever we authenticate to, it must yield a **stable, mappable principal name**,
and the mapping from principal to database role is configuration an administrator
controls.

### 1b. ArcGIS compatibility drags in a legacy token scheme, and it is worse than it looks

Q-17 committed to full ArcGIS FeatureServer compatibility so that existing
clients keep working. Those clients authenticate by calling `/generateToken` and
then sending the token **as a `token=` query parameter**.

**A credential in a URL leaks by design.** It lands in server access logs, in
every reverse proxy and load balancer log in front of us, in browser history, and
in `Referer` headers sent to third parties. This is not our design error — it is
inherited, and the whole point of Q-17 is that unmodified clients work.

We cannot refuse it without breaking the compatibility we chose. What we can do
is bound the damage, and §4 does.

---

## 2. Decision — principals, and there are three kinds

| Principal | Authenticates with | Notes |
|---|---|---|
| **User** | Local password, OIDC, SAML | A person. Owns items (§2.0), holds roles |
| **Service** | API key, or mTLS client certificate *(amended 2026-11-23 by [ADR-315](ADR-315-a-member-signs-in-with-a-client-certificate.md): a client certificate signs a **person** in; a service account has API keys)* | A machine. Never owns items; roles only |
| **Anonymous** | nothing | A real principal, not the absence of one — see §2a |

**Anonymous is a principal.** Open data portals are a normal deployment of a GIS
server, and modelling anonymous as *no identity* produces `if (user == null)`
scattered through every authorization check, which is where bugs live. It gets a
name, it can hold roles, and a layer can be granted to it. Refusing anonymous
access entirely is then a configuration, not a special case.

---

## 3. Decision — tokens are opaque and server-side, not JWT

**Access tokens are opaque random strings, with state in the platform store.**

This was an awkward choice a week ago and is cheap now. [Q-70](../open-questions.md)
made the platform store **mandatory PostgreSQL**, so there is always a
transactional store within reach of every node. The main argument for JWT —
statelessness, so you need no shared store — buys nothing when a shared store is
guaranteed.

What we get instead is the thing JWT cannot give:

- **Revocation that works.** Disabling an account or revoking a session takes
  effect on the next request. A JWT remains valid until it expires, so firing an
  administrator would leave their token live for the token lifetime, and the only
  fixes are a blocklist — which is server-side state, i.e. this decision arrived
  at by a worse road — or lifetimes so short they hurt.
- **Session listing.** An administrator can see and terminate active sessions,
  which is table stakes for an admin surface and impossible with bearer JWTs.
- **No signing-key rotation problem**, and no algorithm-confusion vulnerability
  class.

**Counter-argument, recorded:** a store lookup per request. It is one indexed
primary-key read against a database we already hold a pooled connection to, and
it is cacheable in-process with a short TTL bounded by the revocation delay we
are willing to accept. If measurement contradicts this, §9's condition covers it.

**JWTs still appear at the edges** — an OIDC provider issues them and we validate
one during login. We do not mint them as our own session tokens.

## 3a. Amended 2026-09-11 — the anonymous caller's grants are held, and the store announces changes

**By owner decision** ([D-249](../architecture-debt.md)): offered a thirty-second hold, no hold,
or a hold that hears about changes at once, the owner chose the third — *"tutsun ama anında
haber alsın."*

**What made it a question.** §2a made anonymous a principal so that a public portal is a row
rather than a branch, and the price was that every anonymous request read that row:
`GrantsOfAsync`, a join from `principal` to `principal_role` with two subqueries over group
membership, for a caller with no session. Condition 1 below measured the *session* lookup and
found it immaterial at 24 callers. It never measured this one, and
[pipeline-ceiling](../../benchmarks/pipeline-ceiling/RESULTS.md) found it was the ceiling: the
path that skips it ran 2.6× to 3.9× faster than the one that pays it.

**The shape, and why it has no clock.**

- `AnonymousGrants` holds the anonymous principal's answer. It serves it **only while a
  subscription is up**; before the listener connects, after it drops, or on a server where it
  never connects, every anonymous request reads the store exactly as before. The cache can be
  absent; it cannot be stale.
- **Migration 44** puts a trigger on `principal_role`, on `principal.user_type` and on
  `sharing_group_member` — the three tables `GrantsOfAsync` reads — that calls
  `pg_notify('graticula_grants', schema:principal)`. `TG_TABLE_SCHEMA`, not the writing
  session's search path, so an operator's hand-written statement against a qualified table is
  heard.
- `PostgresGrantsListener` holds **one connection outside every pool** with `LISTEN` on that
  channel, clears the held answer on an announcement for its own store's anonymous principal
  and ignores the rest, proves a quiet connection is alive every thirty seconds, and turns the
  cache off whenever it is not subscribed. It is counted in the connection ceiling.
- **A generation**, because a read and an announcement can cross: an answer read before a
  change and offered after its announcement is dropped rather than kept for ever.

**What that leaves.** The window between a change committing and a listening server clearing
its answer is the notification's own delivery, which is milliseconds; a request already in
flight at that instant finishes on the old answer, as it would have with a store read taken a
moment earlier. **Nothing in the API edits the anonymous principal** — role and user-type edits
take users only, and D-260 closed the group door the same day — so the change this carries in
practice is an operator's SQL, which is exactly the change a timed cache would have missed for
its whole lifetime.

**A signed-in caller is unchanged.** Their session and their grants are read on every request,
so revocation stays immediate; that is §3's reason for opaque tokens, and this amendment does not
touch it.

**Measured** in [benchmarks/anonymous-grants](../../benchmarks/anonymous-grants/RESULTS.md): the
same store, a build with and without the cache side by side — `/rest/info` anonymously at 128
callers **6,394 → 46,775 req/s**, within 8% of the path that skips authentication.

---

## 4. Decision — the ArcGIS token surface, and how its damage is bounded

We implement `/generateToken` and accept `token=` in the query string, because
Q-17 requires unmodified clients to work.

Four mitigations, all required:

1. **Query strings are redacted on those routes before logging.** Not
   "configured to be" — redaction is the code path, and logging the raw query on
   a token-bearing route is the bug.
2. **Header form is preferred and advertised.** Clients that can send
   `X-Esri-Authorization: Bearer …` are told to, in documentation and in the
   capability report.
3. *(Not implemented as written — [D-268](../architecture-debt.md), found 2026-09-15: tokens
   lived twelve hours whatever was asked and were not scoped. `expiration` is honoured since that
   day. **Binding repaid the same day:** `client=requestip`, `client=ip` and `client=referer` bind the token (migration 49, `TokenBinding`), a request from anywhere else is answered as an unrecognised token — 498 on the ArcGIS surface — and a binding that cannot be made is refused rather than issued unbound. A token requested without `client` stays unbound, as ArcGIS clients that send none expect. **The default lifetime repaid the same day:** sixty minutes when `expiration` is not sent, ArcGIS's own default. **The scope repaid the same day, by owner decision on [Q-154](../open-questions.md):** every generateToken issues a session scoped `arcgis` (migration 50), which opens the ArcGIS surfaces and ArcGIS's `/rest/admin/services` operations and not the native `/admin` API; the console's sign-in is unscoped. Mitigation 3 is implemented as written. **Narrowed 2026-10-14 by owner decision:** a referer-bound token presented with neither `Referer` nor `Origin` is admitted rather than refused. ArcGIS Pro binds its portal token to a referer and then sends `portals/self` with no `Referer`; the same token answered 200 on four requests and 498 on that one, so Pro read the portal anonymously and its portal browser failed with *Object reference not set*. The binding exists against a token lifted into another web page, and a browser sends `Origin` or `Referer` with the cross-site requests that could carry it; a caller outside a browser could always forge either header, so refusing the one that sends none bought nothing against it. A header naming somewhere else is still 498.)*
   **A scope is not widened by the browsing-session exchange — corrected 2026-12-11 ([ADR-342](ADR-342-a-remote-mcp-connector-signs-a-member-in-through-oauth.md) §5.11).** `POST /rest/auth/session` exchanged the `gis-session` cookie for a new session with no scope, and its only gate was `Sec-Fetch-Site: same-origin`, which a program that is not a browser sets freely: a `generateToken` token (scope `arcgis`), an OAuth app's token or a remote connector's token (audience `mcp`), sent as the cookie, came back as a full native session that opens `/admin`. **That shipped in v2.0.0 and every release before it, for the ArcGIS-scoped tokens**; the exchange now refuses any session that has a scope or an audience (401).
   **ArcGIS-issued tokens are short-lived by default and separately scoped.** A
   token that leaks into a `Referer` should expire before it is useful, and it
   should not be usable against the admin API. Compatibility tokens grant the
   compatibility surface.
4. **They are revocable and listed like any other session** (§3), so a leak has
   a remedy other than waiting.

**This is a deliberate weakening of the security posture, accepted in exchange
for the migration path**, and it belongs in the record rather than in a footnote.
If §2's *never degrade silently* applies to capabilities, the same honesty
applies to security trade-offs.

## 4a. Amended 2026-09-15 — a token the store does not recognise answers 498 on the ArcGIS surface

§3 resolves an unresolvable token to anonymous, and that stays: the middleware answers *who*, and a
bad token and no token are both *not authenticated*. What it cost was found by an authenticated
review against the showcase. A token was revoked by signing out; the same request with it answered
404 on a private layer and 200 on the folder listing, without the layer in it. The ArcGIS Maps SDK's
identity manager and ArcGIS Pro prompt for sign-in when a response says **498 Invalid token**, and
not otherwise — so a dashboard whose token ran out went quietly empty, and what reached an
administrator was that a service had been deleted.

**The decision.** `Authentication` still resolves such a caller to anonymous, with the anonymous
grants, and marks the principal `TokenWasRejected` — only for a token the caller chose to send as a
header or as `token=`, never for the console's cookie, and never when the store could not be asked.
On `/rest` and `/sharing/rest` a rejected token is answered `498` with `{"error":{"code":498,…}}`,
except on the routes a client uses to recover: `generateToken`, `/rest/auth`, `/rest/info`,
`/rest/whoami` and `/sharing/rest/info`. Every other surface serves the caller as anonymous, as it
did.

**What it does not change.** *(Changed on `/rest/services` by §4b, 2026-11-01.)* A private resource asked for with *no* token is still 404, not 499, so
that the answer does not say the resource exists. 498 says something about the caller's token and
nothing about any resource — the same answer for a public layer, a private one and a path that does
not exist — which is why it could be added without reopening that choice. The cost that remains is
the one 499 would have fixed: a person opening a private layer's URL with no session at all is told
it is not there rather than asked to sign in.

**State.** None new: the flag lives on the request's principal and is gone when the request is.

## 4b. Amended 2026-11-01 — a caller with no token is challenged on `/rest/services` ([D-347](../architecture-debt.md))

**The cost §4a left was larger than it said.** It named a person opening a private layer's URL with no session. The
ArcGIS Maps SDK is that person on every organisation-shared layer: given a portal item, it asks for the item's service
**without** a token first and attaches the token it already holds only when the answer challenges it. Measured with
`tools/sdk-probe/organisation.html` (SDK 4.30, headless Chrome) against a local fixture: the SDK signed in to the
portal, found the organisation-shared hosted layer's item, asked for its FeatureServer anonymously, was answered 404,
and stopped — the layer looked deleted. With nothing changed but that one response rewritten in the browser to
`{"error":{"code":499,"message":"Token Required"}}`, it asked again with its token, loaded the layer and counted its
eight features.

**The decision.** On `/rest/services` (every ArcGIS service face: FeatureServer, MapServer, VectorTileServer,
ImageServer, GPServer, GeometryServer, generateKml), a read refused to a caller who sent **no** credential is answered
`401` with `{"error":{"code":499,"message":"Token Required",…}}` and `Cache-Control: no-store` — `TokenRequired` in
the host. **The disclosure §4a avoided is avoided the other way:** the challenge is the answer for every service such a
caller may not see, *including one that does not exist*, so it still says nothing about which names exist; only a
caller who has signed in is told 404. 401 rather than 499 on the status line, because the access log already uses 499
for a client that hung up (D-132). Not changed: a caller the store could not identify keeps 404 (D-192); a rejected
token keeps 498; OGC API, WMS, WFS, WMTS and the native API keep 404; a browser reading the directory keeps its page;
the console's viewers (`map.js`, `view.js`, `webmap.js`) read 499 as the refusal they already say, and `map.js` tells
the SDK not to open its own sign-in dialog over it.

~~**INFERRED — for the owner's confirmation.**~~ **Confirmed 2026-11-01 by owner decision** (*"Onayla"*: anonymous refusals on `/rest/services` answer 499 for an absent name as for a hidden service; a signed-in caller and the OGC and native faces keep 404). The instruction was to fix the server side of D-347; that the fix is a
challenge for every anonymous refusal on the services surface, rather than for organisation-shared services only
(which would say which names exist), is this session's reading of the trade.

---

## 5. Decision — identity sources

**Amended 2026-09-24: the OIDC row is built — [ADR-088](ADR-088-sign-in-through-an-openid-connect-provider.md).**
Authorization code with PKCE against a provider an operator sets from the console, ending in this ADR's own session.
SAML 2.0 and LDAP follow, by the owner's order; SCIM, API keys and mTLS are as this table leaves them.

| Source | Status | Note |
|---|---|---|
| **Local accounts** | **First-class, always present** | Not a fallback. Air-gapped sites may have no reachable IdP, and Q-15 assumes none |
| **OIDC** | Supported, free | The peer server gates this at **Pro**; Q-49's positioning is that we do not |
| **SAML 2.0** | Supported, free | The peer server gates at **Enterprise**. Still common in government and defence, which are plausible customers |
| **SCIM 2.0** | Supported, free | Provisioning, not authentication. Included because Q-83 put it in scope |
| **API keys** | Service principals only — **built 2026-10-18, [ADR-200](ADR-200-service-accounts-sign-in-with-api-keys.md)** | Long-lived by nature, so scoped narrowly and revocable |
| **mTLS** | Off by default | [ADR-014](ADR-014-tls-and-certificates.md) §6 validates the certificate; **this ADR interprets the identity in it**. That boundary was set deliberately. *(Since 2026-11-23, [ADR-315](ADR-315-a-member-signs-in-with-a-client-certificate.md): a **person** signs in with a client certificate, as ArcGIS Enterprise's PKI does — the transport configured under `Graticula:ClientCertificates`, the identity read by a sign-in provider of kind `pki`. §2's row giving mTLS to a service principal is amended by it; a service account keeps API keys.)* |

**Local accounts are first-class rather than a bootstrap convenience**, and that
is a real position: it means password storage, lockout policy and rotation are
ours to get right rather than delegated to an IdP.

Passwords are stored with **Argon2id**. Failed attempts are rate-limited per
account *and* per source address — per-account alone lets an attacker lock out
every user they can name, which converts a brute-force defence into a
denial-of-service tool.

---

## 5a. Decision — one identity store, and why federation is not needed

*Added 2026-08-16, because the owner asked whether we need separate users the way
ArcGIS has them, and the answer turned out to be recorded nowhere.*

**There is one identity store for the whole deployable, and one list of people in
it.** No second store for administration, none for content, none per surface.

This is the kind of decision §2 of `CLAUDE.md` calls informal when it goes
unwritten, and it was: [ADR-019](ADR-019-portal-server-split.md) §3 fused Portal,
Server and Data Store into one deployable, this ADR listed the identity *sources*,
and [Q-93](../open-questions.md) closed federating into somebody else's Portal.
Three decisions implied a single store and none of them said it.

**The ArcGIS structure is not evidence for two stores — it is evidence against
them.** ArcGIS Server has its own security store and its own primary site
administrator; Portal has members and identity providers. Federation does not
connect the two. Esri's own documentation is explicit that it *replaces* one:
once a site is federated, the portal's security store controls all access to the
server, and that model replaces the server's identity store **including all users
and roles configured in Server Manager**. Afterwards even Server Manager is
entered with a portal account. The two stores exist because two products were
sold separately, on different licence metrics; federation is the repair for that,
not a design anybody would choose from scratch. Building two stores here would
oblige us to build federation to undo them, and Q-93 means we do not even have to
speak its protocol.

**The peer does not contradict this either.** Its console holds no user store at
all: it binds to the server by base URL, reads with an administrative API key,
and requires a forwardable operator bearer through a per-operator BFF for any
mutation, failing closed without one. What is separated there is *surfaces* and
*processes* — not people.

**What is separated, and it is not a second list of users:** the principal kinds
of §2 (user, service, anonymous), and the two authorization axes of
[ADR-018](ADR-018-authorization-and-roles.md) §3 (user type × role). *Administrator
of the server* and *author of content* are told apart by a role on one account,
which is what Portal itself does — the split ArcGIS has between its two stores is
not the split between those two jobs.

**The one thing worth taking from the primary site administrator design is the
failure mode it exists for.** Esri's guidance for disabling that account carries a
warning that reads as a scar: make sure the identity store you are moving
administration to is in working order and available, because if it becomes
corrupted or unavailable you will not be able to sign in to the site at all — and
once the account is disabled, changing the identity store is refused until it is
re-enabled. So their break-glass account is the local one that *bypasses* the
store, and the operation it guards is precisely the one that can lock everybody
out.

§5 makes local accounts first-class rather than a fallback, but the reasoning
given there is the air-gapped site — **a deployment with no IdP, which is not the
same as a deployment whose IdP broke.** The distinction costs nothing today and
that is precisely why it is written down now: §9a records that no external
identity source is built at all (D-10), so there is currently no IdP to break and
every account is local. The lockout arrives with the first one, and it arrives by
a plausible route — treating the IdP as *the* identity store and local accounts as
a legacy to be tidied away. Condition 5 falls due in that change rather than
after it, and [Q-111](../open-questions.md) holds the question until then.

**Where this section's outside evidence comes from**, per
[ADR-030](ADR-030-reading-the-reference-implementation.md) condition 1: the
federation and primary-site-administrator behaviour is from Esri's published
ArcGIS Enterprise administration documentation, which is the citable source
because it is a public description of a public product's behaviour; the peer
console's authentication model is from its **public** repository, logged in
[reference-reading-log.md](../research/reference-reading-log.md). Neither claim
rests on the anonymised checkout, and no part of this decision was derived from
reading its source.

---

## 5b. Decision — an identity change may not incidentally remove the last way in

*Added 2026-09-09 answering [Q-111](../open-questions.md), and the whole of it is
decided before the code exists, on purpose. Nothing external is implemented — no
OIDC, SAML or LDAP anywhere in `/src`, no identity field in `HostSettings`, and no
admin route that writes authentication configuration — so there is nothing today
to misconfigure and nothing to guard. That is precisely why the rule is cheap to
take now and expensive to take later: the first implementation is the moment the
failure becomes reachable, and a rule that arrives with the pull request arrives
after somebody has already chosen the natural shape §5a warns about.*

**The rule.** An operation that changes how people sign in is **refused when it
would leave no administrator able to authenticate** — and it is refused by
default rather than confirmed by a password prompt.

**Re-authentication is the wrong instrument, and that is the substance of this
decision rather than a detail.** A prompt proves *who is asking*. It does not
prove *anybody can get back in afterwards*: an operator who re-types their own
password correctly and then points the server at a dead issuer has satisfied the
prompt and locked the deployment out anyway. The invariant is on the **outcome**,
not on the actor. Esri's own rule, which §5a already reads as a scar, is the same
shape — it refuses the identity-store change while the break-glass account is
disabled, rather than asking the operator to prove themselves.

**This is the sixth instance of a rule this project has already taken**, not a new
mechanism. [ADR-035](ADR-035-role-privileges-are-editable.md) §4b already refuses
to demote, remove or disable the last administrator, and refuses to edit or drop
the `administrator` role. Those guards exist because a deployment that cannot be
administered is not recoverable in band. An identity-source change is the same
loss by a different door.

**Refused by default, and overridable by a request that names the consequence.**
The invariant is *not* that a local administrator must exist for ever — an
organisation adopting central identity is often adopting it precisely to have no
local passwords left to rotate, audit and offboard, and a product that forbids
that fails the review that motivated the move. So the shape is §6c's: the server
refuses to choose, and a caller who means it says so explicitly. What is being
removed is the **accident**, which is the only part worth removing.

**Three predicates in today's code are correct now and become wrong on the day a
principal can authenticate without a local credential.** They are named here so
that the change which makes them wrong is the change that reads them:

1. `PostgresMemberDirectory` counts surviving administrators as *`administrator`
   and not disabled*, while its own comment and its refusal text say
   **"administrators who can still sign in"**. Those are the same sentence today
   and two different sentences the moment authentication has two sources: an
   IdP-only administrator would count as a survivor.
2. `PostgresIdentityStore.AnyPrincipalHoldingAsync` asks only whether a
   `principal_role` row exists — no disabled filter, no credential filter.
3. `Tools/AdminCreator` refuses to create a recovery administrator when that
   returns true. **This is the line at which a lockout becomes permanent**: on a
   store whose only administrator authenticates through a dead IdP, the guard
   reads *healthy* and tells the operator to sign in as the administrator they
   cannot use.

**And the implementation shape may make the rule redundant, which is the honest
caveat.** `local_credential` is already a separate table keyed to `principal`, so
an IdP that is *authentication only* — every principal keeps its row and its
credential — enforces this in the schema and needs no guard. The alternative, an
IdP that becomes the store, is the one that needs all of the above. **That choice
is taken here rather than discovered in a pull request: the identity source is a
source of authentication and never the store.** `principal` and
`local_credential` remain the store.

---

## 6. Decision — first-start bootstrap

On first start with no accounts, the server generates a **one-time setup token**,
writes it to the container log, and refuses all other requests until it is used
to create the first administrator.

Considered and rejected: a default username and password, which survives into
production; and an unauthenticated setup window, which is a race with whoever
scans the network first.

The setup token is single-use, expires, and its use is the first audit entry.

---

## 6a. Decision — password rules are length only, and the floor is 8

*Added 2026-08-14, when the first password anybody actually tried to set was
refused.*

**No composition rules.** Requiring an uppercase, a digit and a symbol
measurably pushes people toward `Password1!`, which is in every wordlist. NIST
SP 800-63B dropped composition requirements for exactly this reason.

**The minimum is 8, lowered from 12.** 12 was our own number with no reasoning
recorded behind it — it was not derived from a threat model, a standard, or a
measurement, and it refused the server's own root password. The alternative on
the table was a direct write to the store to get around it, which is the
outcome that matters here: **a rule nobody can justify does not get followed,
it gets bypassed, and then the stated policy is a lie.** 8 is the floor
SP 800-63B sets for a user-chosen secret, so it is a number with a source.

**What actually carries the weight, and it is not the length rule.** An
8-character password is weak against an offline attack on a stolen hash, and it
was weak at 12 too. The defences that do the work are Argon2id at 19 MiB and 2
iterations per guess (§3), which makes offline guessing expensive, and
`LoginService`'s rate limit, which makes online guessing slow. Neither changed.

**Added 2026-08-24: a common-password check, which is worth more than the length
rule and is not a breach check.** [D-23](../architecture-debt.md) recorded that
`correct horse battery staple` and `Passw0rd!` were treated alike, and recorded
why it had not been repaired: Pwned Passwords is about 10 GB and the k-anonymity
API leaks a hash prefix to a third party, and **neither fits a product whose
baseline is one deployable against one PostgreSQL**. That is still true, so this
is not that.

`CommonPasswords` carries a few hundred **bases** — what sits at the top of every
published list, which is where credential stuffing actually lives — and reads a
password twice before comparing: once literally, once with the letter-for-digit
substitutions undone. Either reading matching, with or without a trailing run of
digits, is a refusal. So `Passw0rd!`, `P@ssw0rd`, `password123` and `Sifre123`
all reach `password` or `sifre`, and `12345678` matches itself.

**Two readings rather than one, and that is not a detail.** A single
normalisation that undoes substitutions turns `12345678` — the most common
password there is — into letters, and the entry stops matching itself. The first
version did exactly that and the tests said so.

**A deployment that wants the real thing points at it.**
`Graticula:CommonPasswordFile` names a newline-separated list of any size, read
at startup and added to the built-in one. A named file that is absent **refuses
to start**, because a deployment that pointed at a breach corpus and silently got
a few hundred entries would believe it had a defence it does not have.

**What it does not claim.** A password it accepts may still be published. §3's
Argon2id and `LoginService`'s rate limit remain what carry the weight against
guessing; this is aimed at the one thing neither touches — a password that is
already known.

**And that is the posture rather than a stage on the way to one — owner decision,
2026-09-11, closing [D-23](../architecture-debt.md).** Asked whether the built-in list
and an optional file should stay as they are, gain an opt-in online check, or wait for
somebody to recommend this for the internet, the owner chose the first. The two things
a breach check needs are still what they were when D-23 was opened: a corpus of about
10 GB, which does not fit *one server against one PostgreSQL*, or a k-anonymity call
that sends the first characters of a password's hash to a third party on every change
— an outbound dependency and a disclosure, on a server that makes no other call out.
**`Graticula:CommonPasswordFile` is the whole of the answer for a deployment that wants
more**, and `SECURITY.md` now says so where a reporter reads it, so an accepted breached
password is a known limit rather than a finding.

**The rule is stated in exactly one place** — `AuthEndpoints.MinimumPasswordLength`
— and every message that quotes a number reads it from there. The setup log
message stated 12 for as long as it took to notice, which is the drift that
teaches people the messages are not worth reading.

---

## 6b. Decision — a password an administrator hands over is dirty, and the server picks it

**Added 2026-08-17 on the owner's correction, which replaced something worse.** The first version
of member creation had an administrator type both the first password and any reset, and its own
hint admitted the consequence: *"this one is known to whoever typed it here."* **A note describing
a hazard is not a control.** It also put one person's habits on another person's account — their
idea of *long enough*, their reuse, their pattern across the three accounts they made that morning.

The owner: *"kullanıcıya yeni parola veremem. sistem bana yeni bir parola verir. bunu kullanıcı ile
paylaşabilirim. ama sistem otomatik olarak o parolayı kirli kabul eder. kullanıcı giriş yapınca
değiştirmek zorunda kalır."* — I cannot give the user a new password; the system gives me one, I can
share it, and the system treats that password as dirty automatically, so the user has to change it
when they sign in.

**The three parts, and each one is load-bearing:**

- **The server chooses it.** `POST /admin/members` and `PUT /admin/members/{name}/password` take
  **no password field at all** — the reset takes no body. A field would let a caller choose somebody
  else's secret, which is the thing being removed. `IssuedPassword` produces sixteen characters of a
  thirty-character alphabet in four hyphenated groups: about 78 bits, and *readable aloud*, because
  it will be. The ambiguous characters are out for Crockford's reason, and the hyphens are there so
  a reader can check they have it.
- **It is returned once and stored only as a hash.** An administrator who loses it issues another.
  The response says so, because *where do I see it again* is the next question and the answer is
  *nowhere*.
- **It is dirty from the moment it exists**, and *must change* is enforced rather than requested.
  `local_credential.must_change` (migration 22) is set by every write the member directory makes and
  cleared **only** by the self-service change. So the way out of *must change* is the member
  changing it, and no argument or endpoint can produce a permanent password on somebody else's
  account.

**How *has to* is enforced: one middleware, not a screen.** A caller whose credential is dirty gets
`403` on everything except the password change, `whoami`, logout, the console's own files, and the
anonymous surfaces. **An allow-list rather than a deny-list**, because a deny-list lets every route
added afterwards through by default, and this control's whole job is that nothing else answers.

- **403 and not 401**, because the credential was accepted and the session is real — which is
  exactly why the caller can be told what to do about it. A 401 would send a client back to sign in
  and land it here again.
- **Signing in succeeds**, and it must: they need a session in order to change the password.
- **The anonymous surfaces stay open.** The services directory answers strangers by design
  (ADR-023) and health answers an outage (D-18). Refusing them would make a dirty password *less*
  than no credential at all, and would break a browser that is signed in and reading a map.
- **`/rest/whoami` reports `mustChangePassword`**, because a server that enforces a rule it does not
  advertise produces a client that signs somebody in and then watches every screen answer 403.

**The flag is read on every request and not stamped into the token**, which is the same rule sharing
and started/stopped follow. Three defects this month came from caching a fact of that kind, and this
would have been the fourth. It also gives the better behaviour: setting your own password takes
effect on the **next request**, in the session you already hold, rather than on your next sign-in.
Measured end to end — issue, sign in, `403` on `/content/layers`, change, `200` on the same session,
administrator resets, `403` again.

**What this does not do, said so the gap is a decision.** There is no invitation flow, because this
server cannot send a message at all — no mail, no token table, no expiry policy — so the alternative
to an administrator relaying a password was no member at all. The issued password does not expire;
it is single-use in effect because the account cannot do anything else until it is replaced, which
is a weaker property than an expiry and a much simpler one. And nothing checks any password against
known breached lists — §6a's common-password check is a few hundred bases and a
deployment's own file, not a breach corpus, and an issued password is generated
rather than chosen so it does not meet either.

## 6c. Decision — a member is removed by disposing of what they own, and the operator chooses how

**Owner decision, 2026-08-18, answering [Q-116](../open-questions.md).** There was no member
delete at all: `/admin/members` could create, list, set a role, set a password, disable and enable.
Disabling covers the case that actually arises — somebody leaves, their account stops working, their
content keeps serving — so the omission was defensible. What it blocked was smaller and real: a test
or a script that makes a throwaway account and does not want to leave it behind, and it left
[ADR-034](ADR-034-server-and-studio.md) condition 1 one sentence short of dischargeable.

The owner: *"bir üye silinirken, eğer ki sahip olduğu gruplar ya da nesneler varsa onlarla ilgili
bir ibare çıkar. şu kadar gruba, şu kadar nesneye sahip diye. ne yapayım diye sorar. sileyim mi,
başkasına mı aktarayım. başkasına aktar dersen, o nesneleri başkasına aktarır. grupların da
sahipliği başkasına geçer. sil dersen hem grubu hem nesneleri siler. şu anda grubumuz yok ama
olacak."*

### The shape

**A member who owns nothing is removed outright.** No question, because there is nothing to ask
about.

**A member who owns something cannot be removed by a request that did not say what to do with it.**
The refusal carries the counts — *this many services, this many folders* — and names the two
dispositions. That is the whole of the decision: the server does not choose, and it does not
proceed on a request that failed to.

- **`transfer`** moves ownership to a named member. The services keep serving, the folders keep
  their contents, and nothing is unpublished. Every URL a client holds keeps working, which is why
  this is the disposition an operator should reach for by default.
- **`delete`** removes what they owned along with them: the services, the layers inside them, and
  the folders. Data in the datastore goes with the layers, as unpublishing already does.

**Groups are in the design and not in the schema.** The owner's *"şu anda grubumuz yok ama olacak"*
is the reason they are named here anyway: a group in the ArcGIS sense — a set of members with items
shared to it — is [ADR-018](ADR-018-authorization-and-roles.md)'s deferred sharing scope, and when
it arrives it is a third owned thing that both dispositions must cover. Writing the disposition
around *owned things* rather than around *services* is what makes that an addition rather than a
redesign.

### What is owned, measured rather than assumed

Three tables carry `owner_principal_id`, and only two of them mean anything:

- **`service`** — live and read; the catalogue reports the owner, and a service holds its layers.
- **`folder`** — live; a folder created by a publisher belongs to them.
- ~~**`layer`** — vestigial. Migration 11 moved ownership onto the service and nothing has read the
  layer column since ([D-33](../architecture-debt.md)). It is written on transfer anyway, because
  leaving a stale principal id in a column somebody may one day read is how the next
  [D-24](../architecture-debt.md) starts.~~ **Gone.** The transfer stopped writing it on 2026-08-24
  ([D-24](../architecture-debt.md)) — the sentence above was false from then — and migration 43
  dropped the column on 2026-09-11 ([D-33](../architecture-debt.md)). A layer's owner is its
  service's owner, which is the only place it was ever read.

**Group layers are not owned and do not appear here.** `group_layer` has no owner column — measured,
not assumed — so a group layer belongs to whoever owns its service and moves with it. That is also
how the ambiguity in the owner's word *grup* was settled: it cannot mean a group layer, because a
group layer has no owner to transfer.

**Data sources are not owned.** Registering one is an administrative act on the deployment, and
`data_source` carries no owner column. So removing a member never orphans a credential.

### The refusals

- **The last administrator cannot be removed**, whichever disposition is asked for. A server with no
  administrator cannot be recovered in band ([D-14](../architecture-debt.md)), and doing it by
  accident while tidying up accounts is exactly how it would happen.
- **A member cannot transfer to themselves**, and the target must exist and not be disabled —
  transferring to a disabled account produces content nobody can administer.
- **A member cannot remove themselves.** Not a safety rule about the server; a rule about the
  request, because the session doing the work would be revoked halfway through it.

## 6d. Decision — a store with no administrator is recovered by a command, not by re-arming setup

*Added 2026-08-25 by owner decision, closing [Q-137](../open-questions.md) and
[D-14](../architecture-debt.md).* The owner's words were *"öyle bir şeyin olamaması lazım.
eğer ki olabiliyorsa uygulama içerisine bir cmd koyalım. kurulum yerine. bir tane
admincreator"* — that state should not be reachable, and where it still is, the answer is a
command inside the application rather than a re-armed setup.

**The state.** A platform store with accounts and nobody holding `administrator` keeps
serving reads and can do nothing administrative. §6's bootstrap does not fire, because
`AnyUserExistsAsync` is true. It was found by running the ADR-018 upgrade against a store
set up before it.

**Why not the obvious answer.** Issuing a fresh setup token on that path would print a
credential to the log every time the last administrator's grant disappeared — and *the last
administrator's grant disappeared* is a state an attacker would like to arrange. The
credential's blast radius becomes wherever logs are shipped, which is a place §6's threat
model never considered.

**What the command needs, and why that is the whole argument.** `dotnet Graticula.Host.dll
tools admincreator` needs a shell on the host and the platform store's connection string.
That is the same access the recovery `INSERT` already required, so it grants nothing to
anybody who did not already have it. What it adds is that the recovery is a supported
operation — with the password policy, the audit trail and the refusals below — rather than
a statement somebody writes at three in the morning against a schema they are reading for
the first time.

**It refuses on a healthy store**, and says so rather than succeeding quietly. A recovery
tool that also works where recovery is not needed is a way to mint an administrator, and
the fact that its user could have done it in SQL anyway is not a reason to make it one
call. This is the security property of the whole thing, and it is what
`A_store_that_already_has_an_administrator_is_refused` covers.

**The password is the operator's and is one-use.** It comes from
`GRATICULA_ADMIN_PASSWORD`, because an argument lands in shell history and in the process
table; `--password` is still accepted, because a recovery at three in the morning should
not fail on ergonomics, and the refusal text says what that costs. The floor is §6a's 8 —
`AuthEndpoints.MinimumPasswordLength`, referenced rather than restated, after a first draft
carried its own 12 and contradicted §6a in the same repository. The common-password list
applies. And the credential is written `must_change`, like every other password this server
issues (§6b), so the account signs in and reaches nothing but `POST /rest/auth/password`
until its owner sets their own — which makes the copy in the shell history stop working the
moment it is used once.

**It repairs as well as creates.** A partial restore can leave the account and lose the
grant; refusing that case would send somebody to SQL for the thing this exists to take away
from them. A grant that does not take is reported with its own exit code rather than
swallowed, because an account that can sign in and do nothing looks like success from the
shell.

**Measured against a real store, 2026-08-25**, not only against fakes. A throwaway schema
at migration 36 holding two principals and no administrator: the four refusals produced
exit 2, 2, 2 and 3; the success path created `admin` with the `administrator` grant and
`unrestricted` type; signing in as it returned **200**; a second run refused with exit 3.
**One thing was found that way and could not have been found otherwise** — the first
draft's success message sent the operator to the members screen, and the members screen
answers **403** while the issued password is still in place. The message now names
`POST /rest/auth/password`, and `The_success_message_names_the_route_that_answers` fails if
it stops.

**What is unchanged.** §6's bootstrap still runs only on a genuinely empty store, and
ADR-035 §4b's guards still refuse every API route that could produce this state. The
command is for the three roads that remain: a migration, a partial restore, and direct
access to the platform store.

---

## 7. What this hands to other decisions

- **RLS delegation (§1a)** gets a stable principal name and an
  administrator-controlled mapping to database roles.
- **Cache keys** get an identity for D-02's grant fingerprints.
- **Ownership (§2.0)** gets an owner: user principals only. A service principal
  cannot own an item, because ownership carries sharing decisions and a machine
  has no judgement about them.
- **Q-75's question is answered in part.** Publishing *data* and publishing
  *code* are different grants. A Python geoprocessing tool is executable code on
  our server, and the role that permits it is **separate from the publisher
  role**, defaulting to administrators only. A publisher uploading a shapefile
  and a publisher uploading a script are not the same risk and must not share a
  permission.
- **Audit** gets a subject. Every mutating request records principal, source
  address, and — for compatibility tokens — that it arrived by that route.

---

## 8. Consequences

- [security.md](../security.md) §6 loses *authentication itself* from its
  unwritten list; **privilege escalation paths and secret handling remain**.
- The platform store gains accounts, sessions, API keys and audit tables. All
  small, all precious, all in the ADR-002 backup path.
- The admin API gains user, role, session and key management — a substantial
  surface, and its **primary user is the GIS administrator** (Q-06a).
- **D-04 multi-tenant isolation is still not addressed.** Authentication tells us
  *who*; it does nothing about one tenant's expensive query degrading another's.
  Explicitly out of scope here so it is not assumed covered.

## 9. Conditions

1. **Session lookup cost is measured**, not assumed. If a per-request indexed
   read against the platform store is material at the concurrency ADR-007
   targets, the in-process cache TTL becomes a stated revocation delay rather
   than an implementation detail.
   ~~**OPEN.** Implemented as one indexed read per authenticated request, with no
   cache. Unmeasured, so A-046 remains `UNVALIDATED`.~~
   *(Discharged 2026-08-27 —
   [benchmarks/session-lookup/RESULTS.md](../../benchmarks/session-lookup/RESULTS.md).
   **0.76 ms serially, and 8.5% of throughput at 24 callers** — 516 req/s anonymous
   against 472 authenticated, ranges not overlapping. At 48 the difference disappears
   into whatever else saturates first. **Measured as a difference between two requests
   that are otherwise identical**: the same *public* layer document asked for with a
   bearer token and without one, so both are legal and both do the same work.
   **So the condition's second branch does not apply**: nothing here is material enough
   to buy back with a cache, the TTL stays an implementation detail rather than becoming
   a stated revocation delay, and revocation stays immediate — a session removed from the
   store stops working on the next request, with no window to document.
   **The first attempt found a defect that was noise**, and it is worth recording: one
   pass at 48 callers showed the authenticated p50 32 ms slower, and three repeats showed
   +7, **−33** and +10. A p50 that changes sign between runs of unchanged code is the
   machine; throughput survives repetition, so throughput is what is reported. This
   repository has caught five wrong latency harnesses and this was nearly the sixth.
   [A-046](../architecture-assumptions.md) is validated by the same run.)*
2. **Token redaction is tested by asserting on log output**, not by reading the
   code. §4.1 fails silently otherwise, and silently is the only way it fails.
   **DISCHARGED 2026-08-20 — and it became due on 2026-08-20 and was missed by half a
   day.** This condition said it *"becomes due in the same change that adds
   `/generateToken`, not before"*. That change shipped that morning with the `token=`
   query parameter and without the redaction, and `Authentication`'s class remark
   still read *"not accepted yet … so it waits for them"* — the code and its own
   documentation disagreeing in the direction of a skipped guard.

   **[Security gate 2](../reviews/security-gate-2.md) found the consequence rather
   than the contradiction**: a `root` session token read out of this server's log file
   and replayed against a private layer.

   `QueryRedaction` is the code path §4.1 asks for — the framework's own request
   logging writes the raw URL before any middleware runs, so it is filtered off and
   this server writes its own line. Seventeen unit tests cover the function and
   `TokenIsNotLoggedTests` asserts on the log itself, which is the form this condition
   demands: a correct function that nothing calls redacts nothing.
3. **Lockout is tested for the denial-of-service inversion** — that locking one
   account cannot be used to lock out an organisation.
   **DISCHARGED**, and the shape of the fix matters more than the test.
   A second limit does not by itself remove the inversion — what removes it is
   *where each limit sits relative to verifying the password*. The address limit
   is a gate before verification, because Argon2id is expensive and the endpoint
   would otherwise be a CPU amplifier. The account limit is consulted only
   *after* verification has already failed, so a request carrying the correct
   password is honoured no matter how much of the account's budget an attacker
   has spent. **Nothing here ever locks an account.** Pinned by
   `LoginServiceTests.The_account_limit_cannot_be_used_to_lock_someone_out`.
4. **The bootstrap token cannot be reused**, tested, including after a restart
   that occurs mid-setup.
   **DISCHARGED.** The token is stored hashed, and redemption marks it used by a
   *conditional* update in the same transaction that creates the administrator —
   so two concurrent redemptions produce one administrator, and a failure partway
   rolls the token back to unused rather than spending it on nobody. A restart is
   simulated by a fresh store over the same database. Pinned by
   `SetupStoreTests.A_token_survives_a_restart_and_is_still_single_use` and
   `..._Two_concurrent_redemptions_produce_exactly_one_administrator`.
5. **A local administrator can still sign in when the configured external
   identity source is unreachable or misconfigured**, and it is tested by
   breaking one rather than by reading §5. **And §5b's invariant is enforced and
   tested**: an operation that changes the identity configuration is refused when
   it would leave no administrator able to authenticate, overridable only by a
   request that names the consequence. The test is the three predicates §5b names
   — the surviving-administrator count, `AnyPrincipalHoldingAsync`, and
   `AdminCreator`'s refusal — each read against a principal who has a role and no
   local credential, which is a state that cannot exist today and will exist on
   the first day this condition is due.
   **DISCHARGED 2026-10-13**, when the half that was only ever walked by hand became a test over HTTP. `NoChangeLeavesNobodyAbleToSignInTests` makes the caller the earlier sentence said nothing could sign in — an administrator who signs in through a provider: a person in the suite's own directory, in a group mapped to `administrator`, signing in with the directory's password — and makes the suite's administrator the last local one by disabling any other enabled local administrator for the length of the test. Then: demoting and disabling it, and disabling and removing it when the directory administrator asks, are each refused `409` **with** `lastLocalAdministrator` in the details — the marker read, because the older only-administrator refusal is also a 409; the directory administrator disables it with `leaveNoLocalAdministrator=true` and it is done; with no local administrator left, turning the directory off is refused with and without the flag, an unchanged save is refused with the marker and done with the flag, and removing the directory is refused because an administrator signs in with it; and the suite's administrator is enabled again and its token administers. It runs in the collection that runs alone, because for a few requests the token every other test uses is refused, and its `finally` enables the suite's administrator and gives the role back whatever failed. **The control:** the refusal taken out of the server for demoting and disabling, the test fails at the first assertion — `answered 200, not 409` — and the next test signs the suite's administrator in and administers, so the `finally` put it back. **Not controlled:** the provider refusals with the guard removed, because without it the directory is turned off while the only enabled administrator signs in through it, and whether that administrator's token still enables anybody afterwards is the question the control would be asking. *Was:* **partly discharged 2026-09-24**, the day it fell due. A *local administrator* is now its own count —
   enabled, holding the role, with a password this server holds (`IIdentityStore.LocalAdministratorsAsync`) — and
   the three predicates §5b names read it where they must: **(1)** demoting, disabling or removing the last local
   administrator is refused `409` with `lastLocalAdministrator` in its details, and done when the request says
   `leaveNoLocalAdministrator=true`, which the console asks before sending; **(2)** `AnyPrincipalHoldingAsync` is
   left as it is, because the startup check that reads it asks the question it answers; **(3)** `AdminCreator`
   recovers a store whose only administrators sign in through a provider. A provider every administrator signs in
   through, with no local administrator, cannot be turned off, and any other change to it is refused unless the
   request names the consequence — §5b's dead issuer. **Measured:** `IdentityStoreTests` counts the two kinds apart
   on a real PostgreSQL; `AdminCreatorTests` recovers the store the old guard called healthy, and fails with the old
   guard put back; and walked once by hand on the local fixture with both its local administrators disabled, demoting
   and disabling the last local one were each refused `409` with the marker, and everything was put back. **Not
   measured, which is why this is partly:** removal and the provider refusals are refused only when the caller is an
   administrator who signs in through a provider, and neither the fixture nor the suites can sign one in without
   risking the fixture's own administrator — the first walk of this scenario did disable it, and it was restored
   with SQL. **The first half is tested as asked since 2026-10-12**: `ALocalAdministratorSignsInWhileAProviderIsBrokenTests` adds a directory and an OpenID Connect provider while their stand-ins answer, stops both, confirms each `/check` now fails, and then signs the suite's local administrator in with its password and administers with the token — with a wrong password still refused as the control. **Not tested over HTTP until 2026-10-13**: a request that sends `leaveNoLocalAdministrator`, the `lastLocalAdministrator` refusal, and the provider refusals on removal — the reason above, unchanged. *Was:* **DUE since 2026-09-24, and not met.** OIDC, LDAP and SAML were built that day
   ([ADR-088](ADR-088-sign-in-through-an-openid-connect-provider.md) to
   [ADR-090](ADR-090-sign-in-through-a-saml-provider.md)) and none of them read this condition. The lockout is
   reachable now: a group mapped to `administrator` makes administrators who have no local credential, Members
   then lets the last *local* administrator be demoted or disabled because other administrators exist, and when
   the provider fails nobody can sign in — and `AdminCreator` refuses the recovery, because an administrator
   exists. *Was:* **NOT YET APPLICABLE, and for the same reason as condition 2.** §9a records
   that OIDC, SAML and SCIM are not built (D-10), so there is no external source
   to break and no lockout to have: today every account is local. The condition
   becomes due **in the same change that adds the first external identity
   source**, because that is the change that creates the failure — and the order
   matters, since the natural implementation is to treat an IdP as the identity
   store and local accounts as legacy, which is exactly how the lockout §5a
   describes arrives. See [Q-111](../open-questions.md).

### 9a. What is implemented, as of 2026-08-13

**Real:** local password accounts with Argon2id (parameters stored per
credential, re-hashed on login when the cost is raised); opaque server-side
sessions with immediate revocation; the first-start bootstrap; and both rate
limits.

**Not built, tracked as D-10:** ~~OIDC, SAML 2.0,~~ SCIM 2.0, API keys, mTLS
identity~~, and the ArcGIS `/generateToken` surface~~. **Corrected 2026-09-24:** `/generateToken`
was built 2026-08-20, and OIDC, LDAP and SAML 2.0 on 2026-09-24
([ADR-088](ADR-088-sign-in-through-an-openid-connect-provider.md),
[ADR-089](ADR-089-directories-and-group-mapping.md),
[ADR-090](ADR-090-sign-in-through-a-saml-provider.md)). This section kept its 2026-08-13 heading
and went on saying otherwise, which is the propagation [D-130](../architecture-debt.md) records —
and it is how condition 5 below, due *in the same change that adds the first external identity
source*, went unread by all three.

**Authentication without authorization, tracked as D-11.** A principal is
resolved and nothing consults it. Q-59 has not decided what the roles are, and
inventing them here is what review O3 warned against. The server says this at
every startup rather than letting it be assumed.

## 10. Assumptions

| ID | Assumption | Status |
|---|---|---|
| A-046 | An opaque-token session lookup per request is affordable at the concurrency ADR-007 targets | `VALIDATED` *(from [the register](../architecture-assumptions.md), which is where an assumption's status lives; this cell said `UNVALIDATED` until 2026-09-09)* — §3's central bet. If false, the fallback is a longer in-process cache TTL, which trades revocation latency for throughput, and that trade should be a stated number rather than a default |
| A-047 | Every provider supporting RLS delegation can accept a principal name we generate, via administrator-controlled mapping | `UNVALIDATED` — §1a. PostgreSQL roles, SQL Server users and Oracle proxy authentication have different naming rules, length limits and case behaviour. A mapping that works on one may not on another |

## 11. Dissent

**Against opaque tokens.** The industry default is JWT and a reader will expect
it; choosing otherwise invites the question at every review. The answer is that
the usual reason for JWT — avoiding shared state — was deleted by Q-70, and
revocation is worth more to an administrator than statelessness is to us.

**Against implementing `/generateToken` at all.** It is a credential-in-URL
scheme we would never design, and §4 admits it weakens the posture. But Q-17's
entire value is that unmodified ArcGIS clients keep working, and a compatibility
layer that requires client changes is not a compatibility layer. The mitigations
bound it; they do not make it good.
