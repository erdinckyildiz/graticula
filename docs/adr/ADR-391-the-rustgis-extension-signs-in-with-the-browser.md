# ADR-391 — The RustGIS extension signs in with the browser

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `HIGH` |
| **Decided** | 2026-12-29 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

The RustGIS extension asks for a user name and a password in a window of its own and calls `generateToken`. A person whose
account is at an organisation's own provider (ADR-088) has no password here, so they could not sign in at all.

The browser sign-in is ADR-076's. An app has to be registered for it, and an administrator would have to do that on every
server before anybody could use the extension.

~~**INFERRED:** the owner asked on 2026-12-29 that the extension leave nothing out, not for this. It is the author's reading.~~
**Confirmed by the owner 2026-12-29** (*"üç sunucu değişikliğini de onaylıyorum"*).

## 2. Alternatives considered

### Alternative A — the app ships registered, at a loopback address (chosen)

**Argument for.** The browser brings the code back by itself. RFC 8252 describes this way for a desktop app.

**Argument against.** Such an app takes whatever port is free, and ADR-076's comparison of addresses includes the port.

### Alternative B — a code that the person copies from the page

**Argument for.** `urn:ietf:wg:oauth:2.0:oob` works without a change to the comparison.

**Argument against.** One more step for everybody, only to avoid a rule that is already written for MCP clients (ADR-342 §5.4).

## 3. Adversarial analysis

Another program on the same machine can ask for a code as this app: the client id is public. It gets one only if the person
signs in on the server's page for it, and that page names the app. A program that listens on the port cannot use a code it
catches, because the exchange needs the PKCE verifier. That is what RFC 8252 §8 accepts for every desktop app.

An app that an administrator registered with an `http://localhost:…` address keeps the port comparison it had: the
registration there is the administrator's word, and a wider one would be a change they did not make.

## 4. Benchmarks

None.

## 5. Decision

1. Migration 166 registers `graticula-rustgis`, "Graticula for RustGIS", with the address `http://127.0.0.1/`. An app that
   an administrator already registered under that id stays as it is.
2. An app that shipped registered is matched at any port of a loopback address, by the rule MCP clients have. The host and
   the path still have to be equal.
3. The extension sends a PKCE challenge (S256) and a `state`, listens at 127.0.0.1 only while the person signs in, and
   keeps the tokens in the system's keychain. The refresh token gives it a new access token when the old one ends.
4. The user name and password stay, for a server without this registration.

## 6. Consequences

**Positive.** Every way of signing in to the server signs in to the extension, a second factor included.

**Negative.** One more app in the list an administrator sees.

**State.** One row in the platform database. The tokens are the person's, in their own keychain.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-076 (the browser sign-in), ADR-342 §5.4 (the loopback rule).

## 9. Revisit triggers

- Another desktop client asks for the same, and the list of built-in apps becomes a list of products.
