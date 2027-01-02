# ADR-402 — An area of a map is kept on the phone, and the map's own page is answered from it

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2027-01-02 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

[ADR-399](ADR-399-graticula-field-opens-maps-and-collects-on-them.md) let a map that is open go on without a connection. It could not be opened without one, and that is how a day in the field often begins. Offline areas are the second half of the third step of [ADR-398](ADR-398-graticula-field-starts-with-location-sharing.md). The owner asked for everything on the list of 2027-01-02 (*"Hepsini yapalım"*), and they are on it.

The app draws a map with a page of Studio in a WebView. The server can already make the offline package of ArcGIS Field Maps, a mobile geodatabase with a replica behind it ([ADR-288](ADR-288-offline-sync-is-in.md)).

## 2. Alternatives considered

### Alternative A — read Esri's package in our app

**For.** One offline format for both apps, and changes go back through the replica. **Against.** The page that draws the map reads services, so either the page would learn a second source of rows or the app would serve a database as if it were a server. The geodatabase needs an extension library on the phone, and its package is made by a job on the server that the person waits for.

### Alternative B — a service worker in the page

**For.** The browser's own answer to this. **Against.** It keeps what the page has asked for, and nobody has looked at most of an area before they take it. Android may empty the WebView's storage, and the app could not say what is there or how big it is.

### Alternative C (chosen) — the app keeps the page, its documents, the tiles and the rows, and answers the page in the server's place

**For.** The page is the same one and asks as it always does. What is collected goes the way it went before, from the phone's own list, once. **Against.** An area is as new as it was last read; §5.3 says when that is.

## 3. Counterarguments to the preferred option

- **It is a second offline way beside ADR-288's.** It is. That one is for Esri's app, which reads nothing else; this one has no replica, because this app never changes rows in place and then merges. It sends each change as it was made.
- **All the rows of an area are read again on each update.** They are, and not what changed since. 50,000 rows of a layer are the most an area takes, and that is 25 requests. `extractChanges` exists for layers with history and could replace this if an update proves slow.
- **A basemap of another server cannot be taken.** Its terms are not ours to answer for, and most forbid it. The person picks one of the organization's own, made of this server's vector tiles.

## 4. Evidence

Measured on the Android emulator (API 35) against the development server.

| What | Measured |
|---|---|
| An area opens without a connection | opened in aeroplane mode, with its basemap and its features |
| What is collected in one | a point added in aeroplane mode was drawn as waiting, and was on the server after the connection came back, once |
| The app is ended during a download | its process was killed at 12 %; Android started the work again within 3 s and it went on from there |
| The connection is lost during a download | it stopped with the reason and went on by itself when the connection was back |
| Two at once | the second waited for its turn, and began when the first was stopped |
| The size that is announced | 33 MB for an area of 4,989 files that takes 33 MB. The first estimate said less than 1 MB: it weighed the tiles and not the blocks they take of the phone, nor the map's page |
| A server that is busy | the first count after the server had started was refused with a 503, which the sheet then showed. The page now asks again, three times |
| Rows follow the connection | the time under the name went from 13:25 to 13:31 within 8 s of the connection coming back |
| Connections kept open | halve the time of a download |

## 5. Decision

### 5.1 What an area is

A rectangle of a web map that the person frames on the map itself, with a name. It holds: the page and its files; the map's documents; the basemap's vector tiles down to *streets*, *buildings* or *doors* (levels 13, 15 and 17); the rows of every layer of this server in the frame, with their shapes; the forms; and the photos of those rows if the person asks for them.

Before it is taken, the sheet says what each closeness weighs, from ten tiles of the area itself, and how many photos there are and how much they weigh, from the first 500 features of each layer. It refuses more than 20,000 tiles, a layer with more than 50,000 rows in the frame, and more than nine tenths of the free room. It then offers the way out: a smaller area, or less of the basemap up close. What was entered stays meanwhile.

A map whose author turned *Offline* off is not offered. Layers of other servers, and image layers, are named as *only with a connection*.

### 5.2 How the page is answered

Every request of the page passes the app first. In an area, an address that is kept is answered from its file, with or without a connection. A layer's queries are answered in the page from the layer's rows, by box, by id and by count. The page is never given the person's token without a connection, and nothing is asked of a server for what is here.

With a connection the app opens the map from the server. Without one, a map or a task opens the area of its map that holds the place, or the newest. A map that was open when the connection went away offers its area. An area also opens from its own card.

Outside the frame the map says that its features are not shown there, and has a way back.

### 5.3 How new it is

The time stands under the map's name, always. Rows are read again when an area is opened with a connection, when the connection returns while it is open, after something the person collected was sent, and when they press *Update*. Tiles and the map's own document are not. If the map was changed in Studio since, its card says so, and *Take it again…* makes a new area, which takes the place of the old one only once it is whole.

### 5.4 The download

Six requests at a time, one area at a time. Each file is kept as it arrives, so an interrupted download goes on where it was. A job of Android's stands beside it, one *started by the user* where the phone has them (Android 14 and later): the download goes on when the app is left, with a notification that shows how far it is and can stop it, and begins again after the phone ended the app or lost the connection. What the person stopped stays stopped.

### 5.5 Whose it is

An area belongs to the person who took it. Nobody else who signs in on the phone sees it. Signing out deletes it, and says so first with the number and the size. What was collected and not sent stays, as before.

### 5.6 Choices that were ours — INFERRED, for the owner to confirm

(a) An area is this app's own, and not ArcGIS's package. Areas prepared in Map Viewer are not listed in this app.

(b) Only this server's own tiles are taken. Where the map's basemap is another's, the first of the organization's gallery is proposed.

(c) Photos are left out unless asked for.

(d) Signing out deletes the areas.

(e) The download uses any connection, also a mobile one. It does not wait for Wi-Fi.

(f) The limits: 50,000 rows of a layer, 20,000 tiles.

### 5.7 Not done

- Areas prepared at the desk for a team.
- Waiting for Wi-Fi, as a setting.
- Reading only what changed since.
- Image layers, map image layers and layers of other servers.
- A record added outside the frame is sent, and is then not in the area.
- iOS (ADR-398 §5.7).

## 6. Consequences

**Positive.** Work can begin where there is no signal, for maps and for tasks.

**Negative.** The page and the app now share an agreement about what the page asks for. A page that began to ask by POST would not be answered in an area.

**State.** None on the server. On the phone, in the app's own storage, one folder for each area: a description, the files under the hash of their address, and a file of rows for each layer. They are removed with the area, at sign-out and with the app, and are not in the phone's backup.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-399 (the page and the collecting), ADR-401 (tasks), ADR-097 (vector tiles), ADR-288 (the package for Esri's app, which stays).

## 9. Revisit triggers

- Updating an area takes longer than people wait.
- A team needs the same area prepared for it.
- An imagery basemap is needed offline.

## 10. Conditions

1. An area opens and is collected in without a connection, and its download survives the app being ended and the connection being lost. **DISCHARGED 2027-01-02** on the emulator (§4).
2. A design review of the screens. **DISCHARGED 2027-01-02**: 28 findings, 1 of them critical and 10 serious, all corrected, and looked at again in Turkish and in Arabic with text at twice its size.
3. A day in the field on a real phone with an area taken before.
4. The owner confirms the choices of §5.6.
