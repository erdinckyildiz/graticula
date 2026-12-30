# ADR-374 — A layer of camera points may hold oriented imagery

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` |
| **Decided** | 2026-12-28 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

ArcGIS Enterprise 12.2's Map Viewer opens the photograph, the 360 degree picture or the drone image that shows a place,
measures in it and draws in it. The layer is a point feature layer whose document carries `orientedImageryProperties`.
This server had point layers with attachments and a pop-up that shows a picture; a picture knew nothing of the ground.

The product owner asked for every capability that Enterprise 12.2 has and this server does not (2026-12-27).

## 2. Alternatives considered

### Alternative A — ArcGIS's oriented imagery viewer

**Argument for.** It is finished. **Rejected:** it is part of Esri's SDK, which left this product (ADR-366).

### Alternative B — a new kind of service with a store of its own

**Argument for.** Pictures could be indexed on import. **Rejected:** every client that reads a feature layer already reads
the camera points; a second store would need its own editing, sharing and backup, and ArcGIS would not open it.

### Alternative C — the point layer, with the published properties beside it

**Argument for.** The web map specification and Esri's public documentation describe the properties, the fields and the
layer type. Queries, editing, sharing, attachments and collaboration stay what they are. **Selected.**

## 3. Requirements

An ArcGIS client reads the layer as an oriented imagery layer. A picture is read by whoever may read the layer, and by
nobody else. A measurement says what it rests on. Everything the pointer does, the keyboard does.

## 4. Decision

**A point layer keeps ArcGIS's `orientedImageryProperties`; the server hands out its pictures under the layer's own
permission; the browser works out what each camera sees, and measures, in one file without a map library
(`oriented-core.js`).**

## 5. What was built

1. **The layer.** Its document says `type: "Oriented Imagery Layer"` and `orientedImageryInfo`. The properties are taken by
   `addToDefinition`, `updateDefinition` and Studio's Settings, and each is checked against the specification.
2. **Where the pictures are.** At the address a feature names, attached to the feature, or in a registered folder or S3
   bucket (an *image store*). Pictures of a store pass through the server, which checks the layer's permission, refuses a
   path that leaves the store, and turns a TIFF into a JPEG. A feature list gets small pictures.
3. **Map Viewer** opens the best picture of a place, or a chosen camera's. Flat, 360 degree and tilted pictures, and
   videos whose track the features give. It goes to the neighbour ahead, behind, left and right; draws the ground a picture
   shows, the other cameras and other layers in the picture; and shows the feature's pop-up.
4. **Measuring.** Distance, area, height and location in one picture, on the ground or on a depth picture; location,
   distance and area from two pictures. The result says how far it may be out, when the layer says how accurate its cameras are.
5. **Drawing.** A point, line or area drawn in the picture becomes a feature of a layer of the map.
6. **Studio** makes a layer from photographs: it reads where each was taken and which way it looked from the file itself
   (Exif, Photo Sphere XMP, DJI's XMP), before anything is sent. A layer's Settings turn oriented imagery on and off.
7. **Collaboration (ADR-372)** carries the properties and attached pictures.
8. ~~**`INFERRED`**~~ — our own choices. Confirmed by the owner 2026-12-30:
   (a) where a layer leaves a value out, the viewer uses a default for its kind: 50 m and 1 m for a horizontal picture, a
   height of 1.8 m for a new layer;
   (b) a depth picture holds the distance along the ray from the camera, and depths between pixels are mixed as inverses;
   (c) measuring is allowed when the layer does not say its accuracy, and the result says that the error is not known;
   (d) drawing is allowed in a layer without the two fields that keep the picture's name and shape. A layer that has them
   keeps the shape as JSON of our own;
   (e) `imagesFromService` in the layer document says that this server hands the pictures out. Other clients pass over it;
   (f) the columns of a layer made from photographs are the published field names in lower case;
   (g) a direction from magnetic north is kept as it is, and the screen says so;
   (h) everybody who may read the layer may read the pictures its features name in the store, and only those.
9. **ArcGIS Pro shows the pictures too** (2026-12-30). Pro finds no picture for a layer whose document leaves properties out, so the
   document says every property. `assumed` names the ones the layer did not give, and this product's viewer passes over them.
   Pro asks for `imagePathPrefix` + `ImagePath` and sends no token with it. For a layer with an image store the prefix is
   therefore `…/FeatureServer/{layer}/images/{ticket}/`, and the same for videos and depth pictures. The ticket says who read
   the document and is sealed with the site's key. It opens the pictures of one layer, for a day at most. Whether that person
   exists and may read the layer is asked again for every picture. A document sent back, copied by a collaboration or used
   to make another layer loses the prefix and the assumed values.
   ~~**`INFERRED`**~~ Confirmed by the owner 2026-12-30: (i) somebody who is given such a document or address can see that layer's pictures until
   the ticket ends, up to 24 hours.

## 6. Consequences

**Positive.** Pictures of a street, a roof or a pole become measurements and features without another product.

**Negative — what it does not do.**
- ArcGIS's MRF tile caches are not read. JPEG, PNG, WebP and TIFF are.
- A picture on another server opens only where this server's content policy allows that server.
- `CameraOffset` and lens distortion are not applied. A direction given as heading, pitch and roll, as a matrix, or as
  omega, phi and kappa is.
- A video is read whole before it plays.
- A hosted layer has no binary field, so a picture's drawn shape is kept as text there.
- A collaboration does not carry the image store: the guest's layer has the features, and pictures only if they are attached.
- Pictures attached to features have no address of this kind, so ArcGIS Pro does not show them.
- Scene Viewer opens it with ADR-375, not with this decision.

**Older faults found and repaired on the way.** `applyEdits` refused an attribute whose name differed from the column's
only in case. Two first uploads at once lost one attachment, because both made the table. A definition with
`hasAttachments: true` was refused although hosted layers take attachments from their first day. Map Viewer's time bar
hid features without a date at *All time*. Layer names were translated when they looked like words of the page. The
schema version a build asks for had not followed migration 162.

**State.** The properties and the image store's name are rows of the platform database (migration 163). Pictures are in the
folder, in the bucket or in the attachment table. Nothing node-local.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-009 (TIFF is read behind our port), ADR-366 (graticula.js), ADR-372 (collaboration).

## 9. Revisit triggers

- Somebody brings an MRF collection, or pictures from a wide lens.
- Videos longer than a few minutes are used.

## 10. Conditions

1. The viewer, the settings and the new-item screen pass the interface review (ADR-034). **DISCHARGED 2026-12-28** — two rounds: two
   serious findings (a refused number whose message was off the screen, and Shift+Enter dropping the last point) and the
   minor ones were repaired, then measured again by the reviewer in English, Turkish and Arabic.
2. ArcGIS Pro opens an oriented imagery layer of this server and shows its pictures. **DISCHARGED 2026-12-30** with Pro 3.7 and a
   private layer: Explore Images at a place opened the right camera's picture, with the ground it shows on the map and the place
   marked in both. The address stopped working when the layer was no longer shared, when the member was disabled and when a
   letter of it was changed.
