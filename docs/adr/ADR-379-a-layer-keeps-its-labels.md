# ADR-379 — A layer keeps its labels beside its renderer

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `MEDIUM-HIGH` |
| **Decided** | 2026-12-29 |
| **Supersedes** | [ADR-117](ADR-117-a-web-map-labels-its-layers.md), in one point: its Alternative B, a layer's own labels, was left for later |
| **Superseded by** | — |

---

## 1. Context

A map could label a layer (ADR-117). A layer could not label itself: its document answered `labelingInfo: null`, and a
`drawingInfo` that came with labels was stored without them, and said so (ADR-377).

The product owner asked that the RustGIS extension leave nothing out (2026-12-29). A layer published from a desktop with
its names on it arrived with none.

~~**INFERRED:** the owner asked for the extension to be complete, not for labels in the server. The server's part is the
author's reading of that request.~~ **Confirmed by the owner 2026-12-29** (*"üç sunucu değişikliğini de onaylıyorum"*).

## 2. Alternatives considered

### Alternative A — labels are a member of the stored symbology document (chosen)

**Argument for.** Whatever copies, saves or restores a layer's drawing already carries that document, so it carries the
labels. No migration, and no second thing to keep in step with the renderer.

**Argument against.** The stored document is a CIM renderer (ADR-052), and in CIM the labels belong to the layer beside the
renderer, not to the renderer. The member is not CIM.

### Alternative B — a column of their own

**Argument for.** The renderer stays pure CIM.

**Argument against.** Every place that copies or replaces a layer's symbology would have to remember the second column. This
repository has paid for that shape of fault many times ([D-130](../architecture-debt.md)).

### Alternative C — CIM label classes

**Argument for.** One vocabulary for the whole document.

**Argument against.** CIM's label class holds a text symbol, an expression engine and placement properties for two placement
engines. This server draws one field's value in one font. The REST form says all of what is drawn here and nothing more.

## 3. Counterarguments to the preferred option

- *A client that writes the CIM document whole can remove the labels without knowing.* It cannot: a document that does not
  mention labels leaves them (§5.3).
- *An older build that reads the document sees an unknown member.* It ignores it, and a save by that build removes it.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Labels are kept, served, compiled into the map's plan and named in the tile style | `LayerLabelsTests` | this repository |
| The FeatureServer and MapServer documents of one layer serve the same labels | `UpdateDefinitionTests` | this repository |
| RustGIS 0.13 could add no layer of a map service | It asked `returnM=true` with `f=geojson` because the layer's document had no `hasM`, and was refused with 400 | measured on the development server, 2026-12-29 |

## 5. Decision

1. The stored document may have a `labelingInfo` list beside the renderer, in the form ArcGIS's `drawingInfo` gives it. Each
   class has one field's value as its text, its text symbol (colour, halo, font), its placement and its scale range.
2. A class with an Arcade expression that is more than one field, with a `where`, or with a field that the layer does not
   have is left out and named in `losses`. What moves, turns or backs a label is not kept, and is named too.
3. A document that has no `labelingInfo` member leaves the labels as they are. `null` or an empty list removes them.
   ArcGIS replaces `drawingInfo` whole. Here the pages that save a renderer do not know of labels, and a saved colour must
   not remove names. **Confirmed by the owner 2026-12-29** (*"üç sunucu değişikliğini de onaylıyorum"*).
4. The labels are served in `drawingInfo.labelingInfo` by both layer documents, drawn by map images and WMS, and published in
   the vector tile style as `symbol` layers. A server without glyphs publishes no such layer, because a style with text and no
   `glyphs` is refused whole.
5. Map Viewer shows a layer's own labels when the map says `showLabels` and gives none of its own. A layer added from a
   service that has labels is added with `showLabels` on. A map saved before this decision does not change.
6. A field that a label reads cannot be dropped while it does, as with a renderer's field.
7. A map service's layer document says `hasZ` and `hasM`, as the feature service's does. It is here because the same work
   needed it, not because it is about labels.

## 6. Consequences

**Positive.** A layer published with its names has them on every map it is added to.

**Negative.** Studio's style page has no control for a layer's labels: they are set by a client that publishes them, or by
`updateDefinition`. A map's Labels panel still overrides them for that map.

**Limits.** A tile carries the first twelve attributes of a layer, so a label from a later column is not drawn from tiles.
Labels of a polygon that crosses tiles are drawn once in each. In map images a bold or italic label is drawn upright and
regular; the document keeps what it was given.

**State.** None of its own. The labels are in the layer's stored symbology, in its row of the platform database (ADR-052).

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-033, ADR-052 (the stored document), ADR-117 (labels in a map), ADR-377 (the door that takes them).

## 9. Revisit triggers

- Somebody asks for a label that is more than one field's value.
- Studio's style page gets a Labels section.
