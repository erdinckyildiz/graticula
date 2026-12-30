# ADR-377 — A layer's drawing is changed through `updateDefinition`

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `HIGH` |
| **Decided** | 2026-12-29 |
| **Supersedes** | [ADR-312](ADR-312-a-hosted-layer-keeps-and-serves-contingent-values.md) §5.5, in one point: a layer's `updateDefinition` refused `drawingInfo` |
| **Superseded by** | — |

---

## 1. Context

A hosted layer's symbols could be written in two ways: on its Studio page, and by `PUT /admin/layers/{name}/symbology`.
Neither is open to a client that signs in as an ArcGIS client does. A token from `generateToken` is refused on `/admin`
by design (ADR-015 §4, ADR-342), so a desktop program that publishes a layer could publish its data and not its colours.

The need came from an extension for the RustGIS desktop program. The product owner asked it to publish layers, and then
asked that it carry their symbols (2026-12-29). ArcGIS clients change a hosted layer's drawing by the layer's
`updateDefinition`, with a `drawingInfo`. This server had that operation and refused that key by name.

**INFERRED:** the owner asked for the symbols to be carried, not for this door. The door is the author's choice.

## 2. Alternatives considered

### Alternative A — `updateDefinition` takes `drawingInfo` (chosen)

**Argument for.** It is the operation that ArcGIS clients call. One change serves them all, and the store, the conversion
and the checks exist already.

**Argument against.** The operation now has three keys that must each be sent alone. A script that sends `drawingInfo` with
`displayField` is still refused.

### Alternative B — the client signs in for `/admin`

**Argument for.** Nothing changes in the server.

**Argument against.** A desktop program would keep a token that can administer the server, in order to change a colour.
The separation of the two tokens is what ADR-015 §4 decided.

### Alternative C — the drawing comes with the data, in the publish request

**Argument for.** One request, and no moment at which the layer has the wrong colours.

**Argument against.** It does not change the drawing of a layer that is published already, and a file such as GeoJSON has no
place for it.

## 3. Counterarguments to the preferred option

- ArcGIS applies every key it is sent. A refusal of the whole request when a second key is there is stricter than ArcGIS.
  ADR-312 §5.5 chose this: a caller told `success` about half a definition builds on the half that is not there.
- `drawingInfo.labelingInfo` is not converted (ADR-052). ArcGIS keeps it. Here it is named as a loss and the rest is stored.
  *(Since the same day [ADR-379](ADR-379-a-layer-keeps-its-labels.md) stores labels that are one field's value.)*

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| A `generateToken` token does not reach `/admin` | 403, measured on the development server | 2026-12-29 |
| A hosted layer's `updateDefinition` changes its drawing in ArcGIS | The page's third example, *Update feature service layer renderer*, sends `drawingInfo` with a `renderer`; read 2026-12-29 | [Update Definition (Feature Layer)](https://developers.arcgis.com/rest/services-reference/online/update-definition-feature-layer/) |

## 5. Decision

`POST /rest/admin/services/{folder}/{service}/FeatureServer/{layerId}/updateDefinition` takes a `drawingInfo` with a
`renderer` object, alone in its request.

1. It is stored by the code that stores what `PUT /admin/layers/{name}/symbology` is sent. The two doors have one body, so
   they convert, refuse, audit, raise `LayerDefinitionChanged` and redraw the kept picture in the same way.
2. Who may do it does not change: `content:publishFeatures`, on a hosted layer that the caller manages.
3. The answer is `{"success": true}`. When something sent is not drawn, `losses` is beside it and names each thing.
   **INFERRED:** ArcGIS's answer has no such member; a client that does not know it ignores it.
4. A `drawingInfo` that is null or has no `renderer` is refused. **INFERRED:** in ArcGIS a null may clear the drawing; the
   reference does not say. The generated appearance is put back in Studio.
5. A table is refused, because it is not drawn (ADR-213).

## 6. Consequences

**Positive.** A program that publishes through the ArcGIS interface can publish the symbols too, without a token that can
administer the server.

**Negative.** `losses` is a member that ArcGIS does not have. A script that changes the drawing with another property must
send two requests.

**Older faults found and repaired on the way.** The conversion dropped two things a `drawingInfo` can carry without naming
them, at every door that reads one. `labelingInfo` is now among the losses. A `classBreaks` renderer's `defaultSymbol` is now
stored, drawn and served; without it a classification's lower limit was dropped too.

**State.** None of its own. The drawing is in the layer's row of the platform database, as before (ADR-052).

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-015 (tokens), ADR-052 (the stored drawing is CIM), ADR-099 (pictures), ADR-266 (webhooks), ADR-312 (the operation).

## 9. Revisit triggers

- A common ArcGIS client sends `drawingInfo` with another key in one request.
- Labels are stored with a layer.
