# ADR-399 — Graticula Field opens maps and collects on them: the map is Studio's own page, the forms are the phone's

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2027-01-01 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

This is the second of the three steps of [ADR-398](ADR-398-graticula-field-starts-with-location-sharing.md): a person in the field opens a web map, sees what is there, adds to it, changes it, and is not stopped by a lost connection. The owner asked for it on 2027-01-01 (*"Evet, harita ve formlarla veri toplamaya başla"*).

Three things were there before. Studio draws a web map with its own engine, `graticula.js` over OpenLayers. A web map can give a layer a form with Arcade in it ([ADR-313](ADR-313-a-map-layer-has-a-form-studio-designs-and-runs-it.md)). Graticula Forms fills in a form natively, offline, with the camera ([ADR-363](ADR-363-graticula-forms-has-a-native-android-app.md)). The question was how much of each a third place should be written for again.

## 2. Alternatives considered

### Alternative A — a native map

**For.** Smooth on an old phone; a basemap kept on the phone is simple. **Against.** A second renderer for every renderer, symbol, label, blend and pop-up Studio has, which would drift from the first from its first day. A map library is a new dependency, and it draws none of those as ArcGIS defines them either.

### Alternative B — all of it a web page

**For.** One code for everything. **Against.** The camera, a position, sending after the app is closed and a queue that outlives the browser's own cleaning are what the native app is for (ADR-363 §1).

### Alternative C (chosen) — the map is a page of Studio's engine, everything around it is native

**For.** A map looks the same on the phone and at the desk, because the same code draws it. What a person touches — bars, sheets, lists, forms, the queue — is the phone's own. **Against.** §3.

## 3. Counterarguments to the preferred option

- **The map is fetched with the page, so a map opens only with a connection.** It does, in this step. Once open it goes on without one. Opening a map without a connection is step 3, and it needs the map's data on the phone, which is the larger part whoever draws it. [ADR-402](ADR-402-an-area-of-a-map-is-kept-on-the-phone.md) is that step: an area taken before opens without one.
- **Two halves that talk can disagree.** They share one narrow interface: the app asks by name and the page answers JSON. What is a layer's form, what may be added and what its Arcade says is decided in the page alone; what is kept and sent is decided in the app alone.
- **Arcade needs the page.** A form with rules cannot be finished while the page is not open. §5.3 says what happens then.

## 4. Evidence

Measured 2027-01-01 on the Android emulator (Android 15) against the dev server, signed in as a member who is no administrator, on a map with a layer each of points, lines and areas and a layer behind a Graticula Form.

| Claim | Evidence |
|---|---|
| A map's symbols, types and pop-ups are Studio's | the map opened on the phone; a pole's type is read as *Ahşap direk*, not as its number |
| A point with a form whose Arcade asks a question only for a damaged pole | the question appeared and was required; the pole was stored at the place under the cross |
| What is collected without a connection arrives by itself, once each | an edit, a line of three points and a Graticula Form kept in aeroplane mode, drawn on the map as waiting; connected again, all three were there within 10 s, each once |
| The work survives the app | killed with three points of an area placed: the map opened again with the three points; killed with the form just open: the record was among the drafts, and was sent from there |
| A point is moved without a form | the pole's stored place is the one under the cross and its other columns are as they were |
| A refusal is read and can be answered | a feature changed without a connection and deleted by somebody else meanwhile: the app says it is no longer there; its deletion, asked for twice, is counted as done |
| A lost connection does not empty the map | deleting without a connection hides that feature only; given up before it was sent, the feature is drawn again |
| An old position places nothing | with the fixes stopped, the dot turned grey within 20 s and the button asked for a position instead of using one |
| A place is given again on the map without losing the answers | a pole code was written, the place changed on the map, and the code was still there; *Back* on the map returned to the form unchanged |
| One press too many can be taken back | a moved pole went back to its place with *Undo* |
| What waits is seen, and is one record | a pole's condition changed without a connection was read changed in its sheet; changed again, it went on with the same record. An answer put back as it was left nothing to be sent |
| Opening what waits does not stop it | held for 20 s with a connection while its form was open, and sent within 5 s of closing it; the app ended with a newer version half written: the older one was held and the newer was among the drafts |
| The map recovers by itself | the connection back, the layers were read again and the notice was gone within 14 s, with nobody touching the map |
| A photo from the camera, and one from the gallery | both stored with the pole and shown in its sheet |
| A viewer cannot add | with that role the map offers no *Add* |
| Graticula Forms still fills in as it did | the same filler: a form filled in, left as a draft and sent |

Unit tests: the page's part in `tests/studio-js/field-core.test.js`, the phone's in `CollectingTest` and `LayerFormTest`.

## 5. Decision

### 5.1 The map

The app shows `/studio/field-map.html` of the server it is signed in to. The page holds nothing but the map; opened in a browser it says what it is. It asks the app for the signed-in person's token before each request and never keeps it. The token goes to the person's own server and to no other: a layer of another server is read without it, and is only looked at.

The list of maps is what the person may open, and is kept for when there is no connection. A map whose author turned it off for field apps (`CollectorDisabled`, `FieldMapsDisabled`) is not listed.

Tapping shows each feature found under the finger in a sheet, as the map's pop-up writes it, with its photos, and what the person may do with it. What may be done is what the server says of the layer. The app adds no rule of its own.

### 5.2 One filler for two kinds of form

*Add* offers the types and templates of every layer the person may add to, or, where a Graticula Form publishes to that layer, the form instead. A form with a question the app cannot ask is left out.

Both kinds open in the same filler, which is now a module of its own (`:fill`) beside the one the two apps already shared. A layer's own form is the one the web map carries, or, without one, its editable fields. The page writes either as a Graticula Form and the app reads it as it reads any other.

The place is given first, on the map: the map is moved until the cross in its middle is on it, or the phone's own position is used. A tap moves the map so that the cross is where the finger was. A line or an area is placed point by point. The form then opens with the place in it, and a point can be given again from there: the form waits behind the map with its answers.

A position of the phone older than 15 s is where the phone was, not where it is. It is drawn grey and nothing can be placed at it, and after the phone was put away the app waits for a new one. A wrong place is the one mistake nobody at a desk would notice.

Moving a point takes one press, so it can be undone with one.

### 5.3 A form's rules are calculated in one place

The Arcade of a web map's form is calculated by the page, with the engine Studio uses, each time an answer changes. It is not written again in Kotlin, where it would be a second implementation to keep equal to the first (the reason ADR-363 needed a shared corpus). If the rules cannot be calculated the record is **not sent**, because an answer they ask for could be missing; it stays as a draft and the app says why.

### 5.4 What is kept, and what is sent

Everything made on the phone — a new feature, a change, a move, a deletion — is written to the phone first and sent from there. Without a connection it waits under **Collected**, and is sent when there is one, by a job Android runs, or by hand. It belongs to the person who made it: signed in as somebody else, the phone neither shows nor sends it.

A change sends only what the person changed, so two people who change different answers of one feature do not undo each other. Two who change the same answer do: the last one stands, as in ArcGIS without branch versioning.

What waits may be opened and changed. Until the newer version is saved the older one stays in the queue, and it is held back while the form is open or a draft of the newer version exists. Looking at a record therefore never takes it out of the queue, and giving up the changes sends it as it was. A change put back to what the server holds leaves nothing to send. What giving something up undoes is said for each kind: a new record is deleted, a move, a change or a deletion is cancelled.

What the server refuses whole stays open with its answers, or goes back to the drafts with *Correct*. What arrived in part goes on from where it stopped. A change to a feature that is gone says so; the deletion of one that is gone has nothing left to do and counts as done.

Points placed and not finished are kept too. They are given up only when the person says so.

### 5.5 Without a connection

What the map has read stays drawn. Tapping, adding, changing, moving and deleting go on. A change then starts from the row the map holds, and the place of a line or an area cannot be changed in it, because what is drawn may be thinner than what is stored. What waits is drawn dashed in orange where it will be, and a feature that waits to be moved or deleted is not drawn where it was. When the connection is back the map, its basemap and the list of maps are read again by themselves. A feature whose answers wait to be changed is drawn and read with the new ones, and its sheet says that they wait. Tapping what waits opens its record. Changing it again goes on with that record, so that one feature never has two.

### 5.6 Choices that were ours, confirmed by the owner 2027-01-02

(a) The map is a page of Studio inside the app, not a native map; a map therefore opens only with a connection until step 3.

(b) Where a Graticula Form publishes to a layer, *Add* offers the form and not the layer's own form as well.

(c) What is collected is sent by itself as soon as there is a connection, with no switch to hold it back.

(d) Two people who change the same answer: the last one stands, and nobody is asked.

(e) A form whose rules cannot be calculated is not sent.

(f) A place is given by moving the map under a cross. A tap brings the map there and a button confirms it; a tap alone places nothing.

### 5.7 Not done

- ~~Opening a map without a connection, offline areas, and tasks. They are step 3.~~ Done since 2027-01-02: [ADR-401](ADR-401-graticula-field-shows-a-persons-tasks.md) and [ADR-402](ADR-402-an-area-of-a-map-is-kept-on-the-phone.md).
- Related records, and the charts and pictures of a pop-up. The sheet says how many it leaves out.
- A form's rule that reads another layer. The form says which it could not read.
- More than one photo in one saving; a second is added by changing the feature again.
- Changing the shape of a line or an area with more than one part or more than 60 points. Its answers can be changed.
- Recording points by walking, without pressing for each.
- Tables, which have no place on the map.
- A position from an external receiver.
- iOS, and distribution in a store (ADR-398 §5.7).

## 6. Consequences

**Positive.** One engine draws a map at the desk and in the field, and one filler fills in both kinds of form. A map made for ArcGIS Field Maps opens with its form.

**Negative.** The page and the app are released apart: an app that was not updated meets a newer page. The interface between them may be added to and not changed. The phone must have a current Android System WebView.

**State.** No migration, no new setting and no new endpoint: the app reads items and layers through the REST API every client uses. On the phone, in the app's own storage: the list of maps, the forms of what was opened, drafts, what waits and the last that was sent. Signing out does not delete what waits.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-313 (the form of a web map), ADR-363 (the native filler), ADR-398 (the app), ADR-353 (Graticula Forms).

## 9. Revisit triggers

- Step 3, when the map's data is on the phone: whether the page can draw from it.
- A real phone on which the map is too slow to be worked with.
- Two people's changes to one answer are lost and it mattered.

## 10. Conditions

1. What is collected without a connection arrives once each, and nothing placed or written is lost when the app ends. **DISCHARGED 2027-01-01** on the emulator (§4).
2. One filler serves both apps and Graticula Forms is no worse for it. **DISCHARGED 2027-01-01:** the unit tests of both, and a form filled in, kept as a draft and sent in Graticula Forms.
3. A design review of the new screens, in Turkish, Arabic and at twice the letter size, with no serious finding open. **DISCHARGED 2027-01-01** in three rounds on the emulator. The first found fifteen faults, one of them critical: an old position could be used as the present one. The second found that opening a waiting record took it out of the queue. The third found nothing serious, and its six minor findings are fixed. Not heard with a screen reader, and German, Spanish and Hindi were not looked at on the phone.
4. A day's collecting on a real phone: whether the map is quick enough, and the camera and the position hold up outdoors. Needs the owner's phone, as ADR-398 condition 4 does.
5. The owner confirms §5.6. **DISCHARGED 2027-01-02:** the owner confirmed all six.
