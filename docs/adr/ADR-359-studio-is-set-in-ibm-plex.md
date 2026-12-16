# ADR-359 — Studio is set in IBM Plex

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-12-16, by owner decision |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

Studio drew its text in the system's own font (`system-ui`, which is Segoe UI on Windows). On 2026-12-16 the owner
said that applications of this kind all look alike, down to the font, and asked whether the look could change,
starting with the font.

A typeface here must draw every language Studio is written in. That is Latin with Turkish, German and Spanish letters,
plus Arabic and Devanagari ([ADR-349](ADR-349-the-interface-in-the-reader-s-language.md)). It must be served by this
server, because the console's policy loads nothing from a third party and an air-gapped deployment has no CDN to reach.
Its licence must allow redistribution.

## 2. Alternatives considered

The owner was shown the Content page and a dashboard in each candidate, side by side with today's font
(`D:/temp/dash-shots/fonts/`), and chose the first.

### Alternative A — IBM Plex Sans, Plex Sans Arabic, Plex Sans Devanagari and Plex Mono (chosen)

**Argument for.** One family with a design of its own for each script Studio uses, and a monospace that matches it.
It is technical in character, and its figures read evenly in tables. It does not look like the system font.

**Argument against.** It is wider than Segoe UI, so a line fits a little less text.

### Alternative B — Source Sans 3, with Noto for Arabic and Devanagari

**Argument for.** Calm, and close to the feel of the Avenir that ArcGIS uses.

**Argument against.** Two families. At the same size it set visibly smaller than today's text, so every size would have
had to change with it.

### Alternative C — Noto Sans

**Argument for.** One family that covers every script in one design.

**Argument against.** It was the most neutral of the three, and the closest to what the owner objected to.

## 3. Counterarguments to the preferred option

- **The first paint uses the system font.** `font-display: swap` draws the text at once and swaps the face in when it
  arrives, so the text does not wait for the font. On a slow first visit the text may visibly change.
- **A form opened offline falls back to the system font.** The form's service worker keeps only what is under
  `/forms/`, and the fonts are under `/studio/fonts/`. A form with no signal is drawn, but not in Plex.
- **Map labels drawn on a canvas keep `system-ui`.** OpenLayers draws them at once and does not wait for a web font,
  so a label could be drawn in one face and redrawn in another. They were left as they were.
- **Pages with their own policy are unchanged.** The REST directory pages (ADR-023) and the OAuth sign-in page load
  no font, and keep the system's.
- **651 KB more in the image.** A page loads only the files for the scripts its text uses: about 77 KB for a Latin
  page.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The licence allows redistribution | OFL-1.1, from each Fontsource package's `package.json` and `LICENSE` | `DEPENDENCY-LICENSES.md` |
| Each language loads its own script's faces, and nothing fails | On the fixture, Turkish loads Plex Sans and Mono; Arabic adds Plex Sans Arabic 400–700; Hindi adds Plex Sans Devanagari 400–700. No font request answered 4xx, and there were no page errors | `D:/temp/dash-tools/plex_check.py`, 2026-12-16 |
| The policies admit it | The console's `font-src` and the form's now name `'self'`; the policy tests pass | `SecurityHeaders.cs`, Host tests |

## 5. Decision

1. **`--sans` is IBM Plex Sans, then Plex Sans Arabic, then Plex Sans Devanagari, then the system's fonts.** `--mono`
   is IBM Plex Mono, then the system's monospace fonts. Every page that defines these variables changes: the console,
   the dashboard, the form, and the map, scene, stream, view and web map pages.
2. **Served by this server, from `/studio/fonts/`.** The fonts are Fontsource's woff2 subsets, unmodified. Plex Sans is
   one variable file per script. Arabic, Devanagari and Mono are one file per weight. The licence is in
   `fonts/plex/OFL.txt`, beside the fonts.
3. **The form page links Studio's copy** (`/studio/fonts/plex.css`) rather than carrying a second one.
4. **The console's policy and the form's admit `font-src 'self'`.** Nothing else in either policy changes.

## 6. Consequences

**State.** None. The fonts are static files in the image.

**Positive.** Studio no longer looks like the system's default, and its typeface is the same on every machine.

**Negative.** §3: a swap on first paint, offline forms and canvas labels in the system font, and 651 KB in the image.

## 7. Dependencies

[ADR-349](ADR-349-the-interface-in-the-reader-s-language.md) (the languages it must draw),
[ADR-287](ADR-287-a-form-is-an-xlsform-filled-online-or-off.md) (the form's policy and service worker).
