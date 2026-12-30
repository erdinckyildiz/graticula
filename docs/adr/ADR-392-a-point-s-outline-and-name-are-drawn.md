# ADR-392 — A marker's outline and a point's or line's name are drawn

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `HIGH` |
| **Decided** | 2026-12-29 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

Two things that a layer's document said were not in the server's map images. They were found on 2026-12-29 by comparing a
RustGIS map with the server's image of the same layer, published from it.

- **A marker's outline.** An `esriSMS` outline is stored as a CIM stroke over the marker (ADR-052). The style that is
  derived from it carried the stroke as a `line` layer. A point has no line, so nothing was drawn: not in map images, not in
  WMS and not in vector tiles. Map Viewer reads the drawing itself and was right.
- **A point's or a line's name.** The renderer put a label only where a polygon has room for one. A label over points or
  lines was compiled, counted in `hasLabels` and never drawn. ADR-379's labels made that visible.

## 2. Alternatives considered

### Alternative A — the outline is the circle's own, `circle-stroke-*` (chosen)

**Argument for.** The style specification has it, this server's plan already compiled it, and one style layer draws the
marker whole.

**Argument against.** A dashed outline cannot be said there. It is drawn solid, and that is named among the losses.

### Alternative B — draw the `line` layer over a point as a ring

**Argument for.** No change to the style.

**Argument against.** Only this server would know it. A browser that reads the published tile style would still draw none.

## 3. Adversarial analysis

Every published point layer with an outline changes how it looks in map images and tiles, without anybody editing it. It
changes to what its document says and to what Map Viewer already draws. Tiles that were made before keep the old look
until they are made again; the style is read fresh, so a client that draws vector tiles shows it at once.

## 4. Benchmarks

None. A marker with an outline is one more circle call.

## 5. Decision

1. In a point symbol, a stroke directly over a vector marker is written as that `circle` layer's `circle-stroke-color`,
   `circle-stroke-opacity` and `circle-stroke-width`. The way back, from a style to CIM, reads them.
2. A name goes at the point, at the first point of a multipoint, and halfway along the longest line of a line feature. An
   area keeps the place it had.
3. A point's name stands on the side its `labelPlacement` says, above right when it says none, with its nearest edge at the
   edge of the marker it belongs to. A bold label is drawn bold; the server's fonts have one weight, so it is thickened. The
   published tile style says the side as `text-anchor` with a fixed distance, and does not say bold.
4. Map Viewer draws the same side and weight.
5. A line's name is drawn upright in a map image, not along the line. The vector tile style still says `line`, so a browser
   turns it.

## 6. Consequences

**Positive.** A map image agrees with the layer's document and with Map Viewer.

**Negative.** A crowded point layer with labels takes longer to draw, because labels are measured now.

**State.** None. Stored documents do not change.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-052 (CIM is canonical), ADR-379 (labels).

## 9. Revisit triggers

- Somebody asks for a map image whose line names follow the line.
