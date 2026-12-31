# ADR-375 — Scene Viewer: light of its own, what stands behind, the place under the pointer, and a welcome

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` |
| **Decided** | 2026-12-28 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

Compared with ArcGIS Enterprise 12.2's Scene Viewer, this product's (ADR-270, ADR-366) had no glow, no control of how a
marker looks behind a building, a Location tool with three fixed notations, no oriented imagery in a scene (ADR-374 left it
to this decision), and opened a new scene on an empty globe. The product owner asked for every such capability (2026-12-27).

## 2. Alternatives considered

### Alternative A — Cesium's bloom as it is

**Argument for.** One switch. **Rejected:** it takes every bright pixel, so a white roof shines beside a lamp. ArcGIS's glow
is of surfaces that give light, and only of them.

### Alternative B — light drawn as soft pictures behind each shape

**Argument for.** Needs no high dynamic range. **Rejected:** it does not follow the shape, and it shows through what stands in front.

### Alternative C — surfaces brighter than white, and a halo made only of what is brighter than white

**Argument for.** The web scene's own terms say it: a material's `emissive.strength`, and the scene's `lighting.glow`.
**Selected.**

## 3. Requirements

A scene saved here opens in ArcGIS with the same meaning, and the other way about: everything new is kept in the
published web scene properties. A scene without light costs nothing more to draw. The keyboard reaches every tool.

## 4. Decision

**The scene reads, draws, sets and writes `emissive`, `lighting.glow` and `occludedVisibility` as the web scene
specification names them; the Location tool holds a place and shows it in the notations the reader chose; a photograph is
found, shown and laid over the scene by the same code as in Map Viewer; and a new scene begins with a welcome.**

## 5. What was built

1. **Glow.** A layer's style has a *Glow* slider; *Daylight* has the scene's *Glow effect* and its amount. Extruded areas,
   solid markers, tubes, glTF models, buildings and meshes give light. The scene is drawn in high dynamic range only while
   a layer shown gives light.
2. **Visibility behind objects.** Markers and labels: always visible, faded, or hidden. A marker on the ground is judged at
   its foot, so the ground never cuts its lower half.
3. **Location.** Decimal degrees, degrees and minutes, degrees minutes and seconds, longitude and latitude, MGRS, UTM,
   USNG and the basemap's own, chosen in *Settings* and kept in the browser; the elevation in metres or feet; the address,
   where the scene names a locator. A click holds the place; each line is copied by its button. A place typed is held too.
4. **Oriented imagery in a scene.** The Location tool finds the best picture of the held place and opens it with all its
   tools. The scene shows where the camera stood, the pyramid it saw through and the ground in the picture. *Look from the
   camera* takes the reader there and lays the picture over the scene, as strong as a slider says.
5. **Welcome.** Over a new empty scene: a global or a local scene, the scenes opened or saved last, scenes of the
   organization, and where to read more. It is not a dialog: adding a layer or choosing a tab also begins.
6. **The scene's picture.** A scene saved without a picture gets one, taken of the view.
7. ~~**`INFERRED`**~~ — our own choices. Confirmed by the owner 2026-12-30:
   (a) a scene that names no `lighting.glow` shows no halo;
   (b) the first *Glow* set on a layer turns the scene's effect on, at half, and says so;
   (c) a symbol that does not name `occludedVisibility` is drawn as before: always visible on the ground, hidden behind
   things at its own height;
   (d) *faded* is 35 per cent;
   (e) *Longitude, latitude* is what ArcGIS's *XY* shows;
   (f) recent scenes are this browser's own list and the reader's own scenes; ArcGIS's page also shows a featured group,
   and this server has none, so the most viewed scenes stand there;
   (g) a picture somebody gave the scene is never replaced.

## 6. Consequences

**Positive.** Night scenes, street furniture behind walls, a coordinate for a report and a street photograph over a model
are done in the browser with nothing else installed.

**Negative — what it does not do.**
- Glow has one strength a symbol. ArcGIS can also take it from a texture (`source: "emissive"`): such a value is kept and
  drawn as the colour's.
- A colour that gives light is drawn a little paler than without, because the tone map turns bright light towards white.
- The picture laid over the scene is flat, as far from the camera as the layer says it sees. A round picture or a video is not laid.
- A drawing made in a picture is made in Map Viewer, not in a scene.
- Labels are of one field. An expression that joins fields is still not drawn (as before).

**Older faults found and repaired on the way.** Since the Esri SDK left (ADR-366), labels of a scene's feature layers were
never drawn: the page did not load the file that reads them, and the code took its absence for a layer without labels.
Models of the symbol gallery were drawn as spheres, and tubes as lines. A label over a model stood at the model's foot.
A scene's own name was translated when it looked like a word of the page.

**State.** Everything is in the web scene document, which is an item. The list of recent scenes and the notations chosen are
in the browser. Nothing node-local.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-270, ADR-366 (CesiumJS), ADR-374 (oriented imagery). Two of Cesium's shaders are mended as they are built — the bloom's
bright pass and the ground test of clamped pictures; both fall back to Cesium's own when a later version words them otherwise.

## 9. Revisit triggers

- CesiumJS is upgraded: look at the halo and at markers on the ground again.
- Somebody brings a scene with emissive textures.

## 10. Conditions

1. The welcome, the Location tool and the style panel pass the interface review (ADR-034). **DISCHARGED 2026-12-28** —
   three serious findings (the scene did not fill its pane, *Copied* was said off the screen, a screen reader's line was
   printed on the page) and the minor ones were repaired, then measured again by the reviewer.
2. A scene saved here with glow and with faded markers is opened in ArcGIS's Scene Viewer and looks as it does here.
