# ADR-398 — Graticula Field: a field app, which starts with sharing where people are

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2027-01-01 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

The owner asked on 2027-01-01 for something like ArcGIS Field Maps, for instance a *Graticula Field Tracker*. They accepted this answer the same day: one Android app, **Graticula Field**, in three steps, and not one app for each.

1. People in the field share where they are, and whoever is meant to see it does. **This record.**
2. The app shows a map and collects data, with the forms of [ADR-363](ADR-363-graticula-forms-has-a-native-android-app.md).
3. It takes tasks ([ADR-286](ADR-286-field-maps-tasks-are-turned-on-in-studio.md)) and offline areas ([ADR-288](ADR-288-offline-sync-is-in.md)).

ArcGIS Field Maps works against this server already, and stays supported. Where somebody was is personal data about an employee. That decides more of this record than the map does.

## 2. Alternatives considered

### Alternative A — a stream service (ADR-324, ADR-381)

**For.** It is there: it takes positions, draws them live and keeps them in a layer. **Against.** Whoever may read the stream sees everybody in it. What a message says about who sent it is not checked. Positions that arrive hours late, from a phone that was offline, have no meaning in it.

### Alternative B — a hosted layer with ownership-based access

**For.** Nothing new to store; every client can read it. **Against.** "See your own rows" is not "these three people see these twenty". A layer can be shared with everyone by one wrong choice, exported, and copied; retention would be somebody's task.

### Alternative C (chosen) — a store of its own, which only this feature reads

**For.** One place says who sees whom, what is kept and for how long. **Against.** The positions are not a layer: no dashboard, notebook or ArcGIS client reads them.

## 3. Counterarguments to the preferred option

- **It is a second way to hold points in a GIS server.** It is. A layer's rules are made for data that is meant to be used widely, and this is the opposite.
- **A web page could do it without an app.** A browser stops giving positions when the screen is off.
- **An app that follows employees invites misuse.** Sharing is started and stopped by the person themselves, the phone shows it the whole time, they can read who sees them, and the record of a day is read with an entry in the audit log. An employer's legal duties remain the employer's; the product does not settle them.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Android lets an app follow a position with the screen off without the background-location permission, if the person started it from the app and a notification stays | foreground service of type `location`, permission *while in use* | [Android documentation](https://developer.android.com/develop/background-work/services/fgs/service-types#location) |

Measured results are added as the conditions are met.

## 5. Decision

### 5.1 Who shares and who sees: a view

An administrator makes a **view**: a name, the members whose location it shows, and the members who see it. Nothing else gives access.

- A member may share only if a view shows them. Otherwise the app says so and sends nothing: positions nobody is to see are not collected.
- A member sees the people of the views they are a viewer of, and always their own record.
- **An administrator is no exception.** One who wants to see adds themselves to a view, which is in the audit log, and the people in it can read it.
- The app and the page name to each person everyone who sees them.

Members of another organisation are in no view. Groups are not in a view either (§5.7).

### 5.2 What the person controls

Sharing starts when the person presses *Start sharing* and ends when they press *Stop sharing*, in the app or on the notification. It never starts by itself: not when the phone starts, not after the app was ended, not on a schedule. While it is on, the notification stays.

### 5.3 What is kept

A position is a time, a place, its accuracy, and the altitude, speed, heading and battery the phone gave. For each person also: whether they are sharing, since when, and when they were last heard.

The organisation's setting has a switch, **off** until an administrator turns it on; the days positions are kept, 30 unless changed, 1 to 365; and the seconds between two positions, 30 unless changed, 10 to 600. Once an hour what is older is deleted. An administrator can delete one person's positions, or all, at any time. Deleting a member deletes theirs.

### 5.4 What the phone does

The app asks for a position at the interval and keeps it when the person moved 10 m or five minutes have passed, so that a parked car does not fill the record and a silent phone is still told from a still one. It sends about once a minute. Without a connection it keeps what it has and sends it later, in order. A position sent twice is stored once: the person and the time are its key.

The server takes what is not older than the record is kept and not more than five minutes ahead of its own clock. It says how many it left out, and the app says so when the phone's clock is wrong.

### 5.5 Studio

*Graticula Field* in the app launcher is a map with the people a reader may see, asked for again every ten seconds, each said to be sharing, stopped, or not heard from. Choosing a person and a day draws their track. Reading somebody else's track is written to the audit log. Administrators make the views and the setting there.

### 5.6 Choices that are ours, `INFERRED`, for the owner to confirm

(a) Off until an administrator turns it on; kept for 30 days.

(b) Administrators see nobody unless a view names them.

(c) A person can share only when a view shows them, and is told who sees them.

(d) Reading another person's track is written to the audit log; looking at the live map is not.

(e) The app is Android only, and has its own application id, `com.graticula.field`, beside Graticula Forms. Both are built from one project, which shares the sign-in and the looks.

### 5.7 Not done

- Groups in a view; only members are named.
- Positions as a layer, in a dashboard or a notebook, and their export.
- Alerts: somebody left an area, or has not moved.
- One person on two phones at once: both are stored as one track.
- iOS.
- Distribution in a store. The file is built by the project; a store asks for a declaration about location, and that is the owner's decision.

## 6. Consequences

**Positive.** People in the field are seen on a map, with no third party's service in between. Access is narrower than a shared layer can be.

**Negative.** A second store of points, with its own rules to keep. The organisation that turns it on takes on duties towards its employees that software does not meet for it.

**State.** Migration 179, in the platform store, each row its organisation's: `location_fix`, `location_sharing`, `location_view`, `location_view_member`, and the built-in app `graticula-field`. A backup holds the positions that were there when it was made, and keeps them as long as the backup is kept.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-204 (organisations), ADR-012 (the hourly deletion runs once a site), ADR-363 (the Android app whose sign-in it shares).

## 9. Revisit triggers

- Somebody asks for the positions in a dashboard or an analysis.
- Views are kept up by hand for so many people that groups are needed.
- A phone's maker ends the app although the notification is there.

## 10. Conditions

1. On an Android device with the screen off, positions go on arriving, and those taken without a connection arrive afterwards, once each.
2. A member who is in no view, one of another organisation and an administrator who is no viewer each see nobody.
3. Positions older than the setting are gone after the hourly deletion, and a deleted member's with them.
4. A real phone in a pocket for a working day: what it costs the battery, and whether its maker's own saver ends the app. Needs the owner's phone.
5. The owner confirms §5.6.
