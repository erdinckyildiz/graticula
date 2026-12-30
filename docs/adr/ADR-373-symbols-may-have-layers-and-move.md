# ADR-373 — A map's symbols may have several layers, in an order, and may move

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` |
| **Decided** | 2026-12-28 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

ArcGIS Enterprise 12.2's Map Viewer lets an author build a symbol from several layers, put them in an order, lock the
colour of one of them, and let marks move along a line. Studio's Map Viewer had one line, one fill or one disc, and drew
an ArcGIS map's multilayer symbol as the plain symbol beside it, or as nothing.

The product owner asked for every capability that Enterprise 12.2 has and this server does not (2026-12-27).

## 2. Alternatives considered

### Alternative A — our own symbol document in the web map

**Argument for.** Small, and shaped for the panel. **Rejected:** a map saved here would then open in ArcGIS without
its symbols, and an ArcGIS map's symbols would still not be drawn here.

### Alternative B — `CIMSymbolReference`, as the web map specification has it

**Argument for.** It is what ArcGIS reads and writes, its specification is public, and the server stores layer styles
as CIM already (ADR-033). **Argument against.** CIM holds far more than a panel can edit. **Selected**: what is not
edited is kept as it was written.

### Alternative C — pictures drawn on the server

**Argument for.** Any symbol, on any client. **Rejected:** a picture does not follow a line and cannot move.

## 3. Requirements

One symbol means the same in Map Viewer, a dashboard, an experience and the layer's own page. An ArcGIS client that is
given a layer's default style draws at least the plain symbol. Motion can be stopped (WCAG 2.2.2), and does not start
for a reader who asked the system for less of it (WCAG 2.3.3).

## 4. Decision

**The CIM symbol is the document, drawn in the browser by one file (`cim-symbols.js`) that every map page shares.**

## 5. What was built

1. **Drawing.** Solid and hatched fills, solid and dashed strokes with an offset, vector and picture marks. Marks stand
   along a line, at its ends, its middle or its vertices, or once in an area. The first symbol layer is the top one, as in CIM.
2. **Motion.** A mark moves along its line, swells and fades, or turns. A map with something that moves has a button that
   stops and starts it. Thirty frames a second; a line carries at most 400 marks.
3. **Studio's Style panel** lists the symbol layers with their colour, width or size, spacing, motion and place; adds,
   removes, hides and moves them, by pointer and by keyboard; and starts from ready symbols for each geometry. *Keep this
   layer's color* locks a layer's colour, so that classes colour the others only.
4. **Across all features.** One switch draws each symbol layer for all features before the next one, so crossing roads join.
5. **A layer's default style** keeps the whole symbol. Its layer document says the plain Esri symbol in `symbol`, as it
   always has, and the whole one beside it.
6. **A tile style** has the line and the fill and not the marks: a style's circle layer over a line draws a disc at every
   vertex. The layer's own page draws from the features where the symbol has more than the tiles can say.
7. ~~**`INFERRED`**~~ — our own choices. Confirmed by the owner 2026-12-30:
   (a) the whole symbol is published as `cimSymbol` beside `symbol`, and `defaultCimSymbol` beside `defaultSymbol`; these
   two names are ours, and other clients pass over them;
   (b) `symbolLayerDrawing` with `useSymbolLayerDrawing` is written on the renderer;
   (c) the ready symbols are ours, not a copy of ArcGIS's styles;
   (d) a symbol layer of a kind that is not drawn (a gradient or picture fill, a character mark) is kept in the document
   and named in the panel;
   (e) motion starts by itself unless the reader's system asks for less motion.

## 6. Consequences

**Positive.** A multilayer symbol survives being saved, opened, made the default and opened again, with everything in it.

**Negative.** The raster faces (WMS and the map service's image) draw the fills and the strokes and leave the marks out. A
moving map draws for as long as it is on screen; it stops when nothing that moves is in view.

**State.** In the web map's document and in the layer's stored CIM. Nothing node-local.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-033 (CIM is what is stored), ADR-099 (picture marks), ADR-366 (graticula.js).

## 9. Revisit triggers

- Somebody needs the marks in a printed map or in a WMS image.
- ArcGIS publishes a property of its own for a layer document's multilayer symbol.

## 10. Conditions

1. The Style panel's symbol layers pass the interface review (ADR-034). **DISCHARGED 2026-12-28.** *(Reviewed 2026-12-28: two critical and six serious
   findings, all repaired and measured again the same day — a number box no longer redraws the panel under the pointer, the
   symbol's own width box is gone where each layer has one, a style that was chosen and not applied is applied by Save, and
   every symbol layer has a number, a picture and a group name. The second look, taken with oriented imagery's review, passed it.)*
