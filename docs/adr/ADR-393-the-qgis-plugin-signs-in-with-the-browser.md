# ADR-393 — The QGIS plugin signs in with the browser

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `HIGH` |
| **Decided** | 2026-12-29 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

The owner asked for a QGIS plugin on 2026-12-29. QGIS has OAuth 2.0 with PKCE of its own: it opens the browser, listens at
a port of this machine, renews the token, and puts it on every request a layer makes. So a layer that is not public stays
live and can be edited, which the RustGIS extension cannot offer.

**INFERRED:** the owner asked for the plugin, not for this registration. It is the author's reading that the plugin should
sign in the way ADR-391 gave the RustGIS extension.

## 2. Alternatives considered

### Alternative A — an id of its own (chosen)

**Argument for.** The page that a person signs in on names the app. An administrator can remove one and leave the other.

**Argument against.** One more row in the list of apps.

### Alternative B — the RustGIS extension's id

**Argument for.** It works without a change to the server; the author tried it.

**Argument against.** The page would ask the person to let RustGIS in, who is using QGIS.

## 3. Adversarial analysis

ADR-391 §3 holds as it is: the id is public, the page names the app, and a caught code is of no use without the verifier.
QGIS sends no `state`. PKCE binds the code to the program that asked, which is what `state` would add here.

## 4. Benchmarks

None.

## 5. Decision

Migration 170 registers `graticula-qgis`, "Graticula for QGIS", with the address `http://127.0.0.1/`, under the rules of
ADR-391 §5.1 and §5.2.

## 6. Consequences

**Positive.** Every way of signing in to the server signs in to QGIS, a second factor included.

**Negative.** One more app in the list an administrator sees.

**State.** One row in the platform database.

## 7. Assumptions this decision rests on

None in the register.
