# ADR-355 — A dashboard is drawn in its author's look: the theme resource, an indicator's conditional settings and icon, a widget's colours, and only this server gets the session

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM`. Every key read here was found in real ArcGIS Dashboards items (§4) and three of them were drawn side by side with ArcGIS Online. The defaults where an item says nothing are `INFERRED` (§5.8) |
| **Decided** | 2026-12-15, by owner direction (§1). Every detail the owner did not state is `INFERRED` |
| **Supersedes** | — (amends how [ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md) draws an item, not what it reads or writes) |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

---

## 1. Context

The owner, on 2026-12-15: *"dashboard kartları arcgis te daha görsel gibi geliyor"* — the dashboard cards look more
visual in ArcGIS. Asked whether that meant the widgets on a dashboard or the cards of the designer's *Add an element*
picker, they answered *both*.

The cause on the dashboard was not a style choice. It was keys that [ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md)
read past:

- An item's theme is usually not in the item. In 114 of the 521 corpus items it is `{type: "resource", id: "user"}`, a
  pointer to `resources/themes/user.json`, which holds the colour scheme, the corners and the spacing. Graticula drew
  those 114 items in its own light or dark theme.
- An indicator's colours, icon and sizes are in `defaultSettings`, and an author's thresholds are in
  `belowReferenceSettings`, `aboveReferenceSettings` and `equalReferenceSettings`. Graticula read the text and drew
  every indicator the same.
- A widget's own `backgroundColor`, `textColor` and header colours were not read.

The picker was a list of words. ArcGIS's has an icon for each kind.

## 2. Alternatives considered

### Alternative A — Make Graticula's own cards more visual

**Argument for.** One design, under our control, and the same for every dashboard. No author's colour can make a
card unreadable.

**Argument against.** The dashboards are not ours. An author who made the card red when a value falls below its
reference made a statement, and drawing it grey loses it. A theme we invent is a second look an ArcGIS user must
learn, and [ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md) is about running their items.

### Alternative B — Draw what the item says (chosen)

**Argument for.** The item already holds the look, and the ArcGIS user chose it. Reading it costs no new format.

**Argument against.** An author's colours can be unreadable, an icon is an SVG string from the item, and a theme
resource is one more request. §5 answers each.

## 3. Counterarguments to the preferred option

- **Colours from an item are untrusted input.** They are accepted only as colour literals (`#rgb`, `#rrggbb`,
  `#rrggbbaa`, `rgb()`, `rgba()`), never as CSS text. A text colour that does not reach 4.5:1 against its background
  is replaced by a readable one, which is a change ArcGIS would not make.
- **An icon is markup from the item.** It is never inserted into the page. It is used only as a CSS mask image from a
  `data:` URL, so it cannot run script or load anything, and it is drawn in one colour.
- **A second fetch per dashboard.** It is made once per theme id and cached for the page.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The theme is often a resource | 114 of 521 corpus items | D:/temp/dash-corpus, measured 2026-12-15 |
| ArcGIS's defaults are square corners and default spacing | 27 of 30 public theme files have `corners: "square"`, 26 of 30 `spacing: "default"` | the same corpus |
| Conditional indicator settings are used | `belowReferenceSettings` in 12 items | the same corpus |
| The result is close to ArcGIS | three public items drawn by ArcGIS Online and by Graticula, screenshots side by side | `side_by_side.py`, 2026-12-15 |
| The session token stayed on this server only because of the CSP | with the CSP bypassed in a test, the old `api()` sent `Authorization` to another origin; the new one does not | `leak_probe.py`, 2026-12-15 |

## 5. Decision

A dashboard is drawn in the look its item describes.

1. **A theme resource is read.** `{type: "resource", id}` with an id of 1–64 letters, digits, `_` or `-` fetches the
   dashboard item's own `resources/themes/{id}.json` from this server. Its colour scheme sets the page, element, text, muted,
   link, danger, border and tab colours; `corners` (square, soft, round) and `spacing` (compact, default, spacious)
   set the radius and the gap. An item's overrides are applied last.
2. **An indicator uses the settings its value selects.** Below, above or equal to the reference picks that settings
   block if it exists, else `defaultSettings`. The block's background fills the card, its text colour is the ink, and
   the sizes of the top, middle and bottom sections share the card's height in proportion. A filled card has one ink
   that reads on its fill. An author's line colour that does not read is moved toward black or white only as far as it
   must, so a status hue stays a hue.
3. **An indicator's icon is drawn** left or right of the value, as a one-colour mask, in the settings' fill colour.
   Only SVG of at most 100,000 characters is accepted.
4. **A widget's own colours are drawn**: its background, its text, and its header band.
5. **More of a rich-text widget's style is kept**: font family, widths and heights, float, borders, padding and
   letter spacing. `position`, `z-index`, `transform` and `url()` are still refused.
6. **A category selector built from features** with no field named takes the field from its actions' field map, else
   the layer's display field, else the object id. It drew *Null* on every button before.
7. **The picker shows an icon for each kind**, beside its name and its hint.
8. **Defaults, by owner decision of 2026-12-16.** Where an item names no corners they are **soft** (4 px), not ArcGIS's
   square: *"Ben soft istiyorum."* 27 of 30 ArcGIS theme files name square, so an author's dashboard that names it is
   drawn square, and one that names nothing looks a little rounder here than in ArcGIS. The spacing is the default, as
   in 26 of 30 (*"kare ve varsayılan uygun"*, then soft for the corners). Where a theme resource cannot be fetched,
   the item is drawn in Graticula's light or dark theme and nothing is announced. The 4.5:1 replacement of an
   unreadable text colour is ours, not ArcGIS's.
9. **The session goes only to this server.** A request from a Studio page sends `Authorization` only to the page's
   own origin; elsewhere it sends no credentials. Until now the Content Security Policy was the only thing that kept
   the token from a layer URL on another host. The same guard was put in the other Studio scripts that send the
   token: `console.js` (including the ArcGIS SDK's request interceptor, which matched by prefix), `webmap.js`,
   `form-attachments.js`, `webmap-popup-elements.js`, `assistant-help.js`, `webmap-assistant.js`, `scene.js`,
   `forms/fill.js`, `locator-studio.js` and `stream.js`, where the socket token goes only to the same scheme and host.
   A widget whose layer is on another server says so: *Its layer is on another server (host), and this dashboard
   reads layers only from this server.*

## 6. Consequences

**Positive.** The 114 resource-themed items, and every indicator with thresholds, look as their authors made them.
The token is safe if the CSP is ever widened.

**Negative.**
- An author's colours can make a dashboard look worse than Graticula's own theme would.
- A dashboard whose layers are on ArcGIS Online draws no data, by owner decision of 2026-12-15 ([Q-242](../open-questions.md)): its data is loaded into Graticula instead.
- What is still not read is [D-648](../architecture-debt.md).
- `stream.js`: a stream service whose `streamUrls` name a different host than the page, as behind some proxies,
  now gets no token. Checked on dev before release (condition 2).

**State.** None in the catalogue: nothing new is stored, and the theme resource is the item's own. At runtime
the page caches a fetched theme for as long as it is open.

**Ports created.** None.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | ArcGIS's theme resource keeps the shape seen in the corpus (`colorScheme`, `corners`, `spacing`) | Observed, not documented |

## 8. Dependencies

**Depends on**: [ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md), [ADR-354](ADR-354-the-dashboard-designer-takes-arcgis-dashboards-shape.md).

**Depended on by**: [ADR-356](ADR-356-the-dashboard-builder-takes-arcgis-dashboards-controls.md).

## 9. Revisit triggers

- An item whose theme resource has keys this reads past, or a `type` other than `resource`.
- The owner answers [Q-242](../open-questions.md) with *yes*: the same-origin rule of §5.9 is then the thing that
  changes, and it changes in all eleven scripts.

## 10. Dissent

None recorded.

## 11. Conditions

1. **The owner confirms the `INFERRED` defaults of §5.8.** **DISCHARGED 2026-12-16:** default spacing as written,
   corners soft rather than square (§5.8).
2. **The stream token on dev.** A stream layer is opened on dev.graticula.com behind its proxy and still receives
   data.
   **PARTLY DISCHARGED 2026-12-15.** The socket address is `SocketAddressOf`: the request's scheme and host, which
   `CallerAddress` rewrites from a trusted proxy's forwarded headers. Behind dev's Caddy the same rewrite makes
   `/rest/info` name `https://dev.graticula.com`, so a stream document there names `wss://dev.graticula.com/…`, which
   is the page's own host and scheme, and the token is sent. What is still owed is the live check itself: dev had no
   stream service on 2026-12-15, signed in as an administrator, so no socket was opened.
   **DISCHARGED 2026-12-31.** A private stream service was made on dev from a public vehicle feed asked every 10 seconds, and its page
   opened in Chrome. The page opened one socket, `wss://dev.graticula.com/ws/services/…/subscribe`, with its token; 70 messages came in
   40 seconds and none closed it. The service was then deleted.
3. **A ux-designer review of the cards and the picker**, as every screen gets.
   **DISCHARGED 2026-12-15.** Three rounds against the fixture, read-only. The fixture's dashboard has no filled
   indicator, so the reviewer rewrote the item's `/data` in the browser only, with four fills: navy, orange with white
   text, grey #777, and pale with a pale icon. Its first verdict was *rework*: one critical finding, three major, four minor.
   Each was checked against the code before it was fixed:
   - **Critical.** A fill set the card's background and not its text, so the title, the download buttons and the focus
     ring kept the page's ink: 2.27:1 on navy. A filled card now has one ink (`cardInk`: near-black, white, or pure
     black on a middle grey, where neither of the first two reaches 4.5:1), and its buttons and focus ring take it.
     Navy measures 7.84:1, grey 4.69:1.
   - **Major.** An author colour that failed its threshold became black, which removes the hue that carries a status.
     It is now moved toward black or white only as far as it must (`nearestReadable`). A neutral colour, such as white on
     orange, goes to the card's ink instead, because mixing it gives grey. The second round found that grey.
   - **Major.** At 390 px the value was 22 px and the lines 10 px. The body of an indicator now has a minimum height of
     160 px on a phone, with a font floor of 14 px, and the frame grows around it. The second round found the value hidden
     under the buttons when the minimum sat on the wrong element.
   - **Major.** At 390 px the picker stopped at *Map*, with no sign that more kinds followed. The list now uses the
     screen's height and fades at its foot only while more is below.
   - **Minor.** The indicator's *123* icon read *12ɜ*; it is now *#*. The gauge and the number selector were drawn
     smaller than the rest and were redrawn. The tile rows were of uneven height.
   - **Answered, not changed.** A long line is fitted to its card instead of wrapping, as ArcGIS fits indicator text.
     The longest German line measured 13.09 px at 1280.
   axe-core (wcag2a, 2aa, 21aa, 22aa) found nothing on the dashboard or on the 14-kind picker. **Not judged:** the
   theme resource's corners and spacing, header bands and themed tabs, because the fixture's item names none of them.
   They were compared with ArcGIS Online in the side-by-side shots (§4) instead.
