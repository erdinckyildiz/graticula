# ADR-382 — An organization, and the project, may say something to whoever opens Studio

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on the banner, the notices and their addresses (tested) · `MEDIUM` on reading announcements by default (§5.6) |
| **Decided** | 2026-12-29, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.6 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | Adds a second request to what [ADR-352](ADR-352-a-server-tells-graticula-com-it-is-running.md) §6 says a server makes |
| **Superseded by** | — |

---

## 1. Context

ArcGIS Enterprise has two ways to tell people something, and this product has neither.

An organization shows a line across the top of its pages (*this is the test system*), and a notice that somebody accepts before going on. Many
public bodies must show such a notice before anybody signs in. Since 12.2 the portal also shows announcements from Esri to its administrators:
security patches, and versions that go out of support. A Graticula administrator learns of a security release only by looking at the
repository.

## 2. Alternatives considered

### Alternative A — the organization's texts only

No request leaves the server. An administrator who does not follow the repository keeps running a version with a known hole.

### Alternative B — the server asks whether *its* version has news

The answer would be exact and small. It would also tell the project which version runs at which address each day, which is more than ADR-352
sends in a week.

### Alternative C (chosen) — both kinds, and the project's are one public file that every server reads whole

The server reads the file and decides by itself what concerns it.

## 3. Counterarguments to the preferred option

- **A second request that nobody asked for.** It is under the switch of the first one, sends nothing, and has a switch of its own in System ›
  General.
- **Whoever can change the file can speak to every administrator.** §5.3 limits what can be said: plain text, and links to the project's own two
  places only.
- **A notice is not a control.** It is drawn by the page. Somebody who calls the REST API does not see it, in ArcGIS as here.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| ArcGIS's three settings and their values | `portals/self/settings` and its `update` | Esri's REST API reference, *Portal settings* |
| Announcements: list, one, dismiss | `portaladmin/system/announcements` | Esri's Portal Administrator API, 12.2 |
| A page as tall as the window keeps its height under a banner | Map Viewer, Scene Viewer, dashboard, experience, stream and shared map: the page is 844 of 844 px at 390 wide and 900 of 900 at 1440 | measured 2026-12-29 |

## 5. Decision

### 5.1 The banner and the two notices are the organization's settings

Kept as one setting for each organization, and changed by whoever may manage the server, in Studio under Organization › Settings › General, at
`/admin/settings/notices`, or at ArcGIS's `portals/{id}/settings/update`. `portals/{id}/settings` answers anybody, because the notice is for people who
have not signed in. Names and values are ArcGIS's. A setting that this portal does not have is refused by its name; what `settings` answers can
be sent back as it is.

The texts are plain. A web address in them can be followed, and nothing else in them is markup.

### 5.2 Where they are drawn

`org-notices.js` is loaded by Studio's pages, Map Viewer, Scene Viewer, dashboards, experiences, streams and shared maps, and is a comment when there is
nothing to show. The banner takes room above the page and does not cover it. A notice is a dialog that Escape does not close. Its answer is kept for
those words: other words are asked about again. Somebody who is not signed in answers once for the browser tab. A member answers once until they sign out, in every tab of that
browser, and another member is asked for themselves. Declining signs a member out, and the sign-in page says so;
somebody who is not signed in stays at the notice.

### 5.3 The project's announcements

Once a day one node of the site reads `https://graticula.com/announcements.json` with a plain `GET` that says nothing about the server. As with any request,
the site sees the address it comes from. The file is at most 256 KB, no redirect is followed, and a link that does not go to graticula.com or to the
project's repository is dropped. An announcement may name the versions it is for (`from`, `before`), the operating system, an expiry and a severity, and
may carry its words in other languages. The server leaves out what does not concern it.

`GRATICULA_TELEMETRY=off` turns this off together with ADR-352's report, and `CI` does too. An administrator may turn off only this.
`GRATICULA_ANNOUNCEMENTS_URL` names another file, for a network that has its own copy. The format is in `deploy/announcements/README.md`.

### 5.4 Who sees them

Whoever runs the server: a holder of `admin:manageServer`, and only the system administrator where there are several organizations. The most severe one that
is not dismissed is a line above every screen. All of them are in System › General. Dismissing is each administrator's own.
`/portaladmin/system/announcements`, `/{id}` and `/{id}/dismiss` answer as ArcGIS's do. No other part of `/portaladmin` is here.

### 5.5 What it does not do

- **Public forms and pages inside another site show neither** the banner nor a notice.
- **One text for all languages** in the banner and the notices, as in ArcGIS.
- **No record of who accepted.** What was shown, and when it changed, is in the audit log.

### 5.6 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) Announcements are read by default, under the telemetry switch. (b) Forms and embedded pages are left out. (c) An answer lasts for a tab, or for
a member's sign-in, not for a day or for ever. (d) The limits: 300 characters for a banner, 100 for a title, 10,000 for a notice. (e) `portals/self/settings` is public. (f) An
announcement's line is on every screen of the console, not only on an overview.

## 6. Consequences

**Positive.** A public body can meet its notice rule without a proxy in front. A security release reaches administrators within a day.

**Negative.** Each page asks one more small question, answered 304. The project now has a file to keep true.

**State.** Two server-wide settings (`announcements`, `announcements_read`), one for each organization (`notices`), and the table
`announcement_dismissed` (migration 168) with the tenant's row-level policy. A notice's answer is in the browser.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-352 (the switch), ADR-012 (one node of the site), ADR-204 (what is an organization's and what is the server's), ADR-351 (a script each page loads).

## 9. Revisit triggers

- An organization must prove who accepted a notice.
- The project's file is ever used for anything but its software.

## 10. Conditions

1. **DISCHARGED 2026-12-29.** Tested: what an announcement is let say and whom it concerns, what is refused, and the ArcGIS addresses.
2. **DISCHARGED 2026-12-29.** The banner, the notice and both settings cards pass the interface review (ADR-034): one round, eighteen findings and none critical, all repaired and measured again in
   English, Turkish and Arabic at 320 to 1440 pixels.
3. **DISCHARGED 2026-12-30.** `announcements.json` is on graticula.com, with no announcement in it, since v2.0.24 carries this.
