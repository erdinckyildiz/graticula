# ADR-403 — Layers are checked against rules, and what breaks one is a task on a map

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2027-01-02 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

The owner asked for everything on the list of 2027-01-02 (*"Hepsini yapalım"*). Data quality is the fourth item: what is wrong in a layer is found, shown on the map, and becomes work for somebody in the field.

A layer can already refuse some bad values when they are typed: a list or a range of a field ([ADR-065](ADR-065-domains-and-subtypes.md)), a form's conditions. Nothing looks at what is already there, and nothing looks at where features are in relation to one another. ArcGIS has Data Reviewer and topologies for that, both of them in Pro and its own geodatabase.

## 2. Alternatives considered

### Alternative A — a topology, as a geodatabase has

**For.** ArcGIS users know it. **Against.** It is a dataset of its own with dirty areas and its own editing, it knows nothing of values, and it can only hold rules about layers of one dataset.

### Alternative B — checks written in SQL or Arcade

**For.** Anything can be asked. **Against.** Whoever knows that a pipe has to be in its zone is seldom somebody who writes SQL. A condition of one's own is one kind of rule here, for those who do (§5.2).

### Alternative C (chosen) — an item with rules, and a layer of findings

**For.** A finding is a feature with a place, so a map, a filter, a dashboard and the field app read it without a word of new code. It is a task of a map ([ADR-286](ADR-286-field-maps-tasks-are-turned-on-in-studio.md)), so giving one to somebody, telling them and doing it on a phone are there already ([ADR-400](ADR-400-members-are-told-and-the-server-sends-mail.md), [ADR-401](ADR-401-graticula-field-shows-a-persons-tasks.md)). **Against.** §3.

## 3. Counterarguments to the preferred option

- **A run reads whole layers.** It does, every time. Findings that are gone can only be told by looking at everything, and §4 says what it costs.
- **The findings layer can be edited by anyone who may edit it, past the page.** That is what lets Map Viewer, Field Maps and a script work with it. The next run puts right what it can: a finding whose fault is still there is open again.
- **Two people can write the same rule twice, in two checks.** They can. A check is somebody's list, as a dashboard is.

## 4. Evidence

Measured 2027-01-02 on a development machine against PostgreSQL 16 with PostGIS, in EPSG:4326.

| Claim | Evidence |
|---|---|
| Each of the 18 kinds finds what was planted, and nothing else | two layers with planted faults: the findings are the planted ones |
| A run knows what changed | a fault corrected is closed as corrected; one kept as right does not come back; one marked corrected and still there is open again with a count; a rule taken out closes its findings as withdrawn |
| Parcels that share an edge do not overlap | with a tolerance of 1 mm. Without it neighbours in degrees overlapped by the rounding of their last digit |
| A layer of 250,000 parcels | a value filled in 0.4 s, no two alike 0.7 s, size 0.9 s, sound shapes 2.5 s, no two in one place 10.8 s, no overlaps 12.0 s |
| Rules are tried before they are saved | the same look, shown and not kept |

Unit tests: `AQualityRuleFindsWhatBreaksItTests`, `quality-core.test.js`.

## 5. Decision

### 5.1 A check, a finding and where it is kept

A **Data Quality Check** is an item like any other: owned, shared, copied, moved. Its content is JSON: the rules, the layer its findings are in, the map that layer is on, when it runs, whom a new finding is given to and in how many days it is due. It is checked when it is saved, and what is wrong is said in a sentence.

A **finding** is a row of a hosted point layer that the first run makes, with its map. It has a task's columns, so the map's task list is the list of findings, and eleven of its own: the rule, the layer and feature, the other feature where there is one, what was found, how it ended, when, and how often it came back. One fault is one finding for as long as it is there: the key is the rule, the feature and the other feature.

A finding of a feature that has a place is where the fault is: the spot where two areas meet, the end that is loose, the crossing of an outline. Otherwise it is where the feature is.

### 5.2 Rules

Eighteen kinds in three groups. Of values: has a value, between two limits, one of a list (written, or the field's own), written in a form (e-mail, telephone, web address, digits or a pattern of one's own), so many characters, no two alike in one field or several together, two fields fit together, found in another layer, and a condition of one's own that no feature may fit. Of shapes: has a shape, is sound, area or length, no two in one place, no overlaps, lines meet at their ends. Against another layer: inside it, near it, away from it.

A rule is about one layer, may be about some of its features only, has a severity, and may carry a line on what to do. What is empty is the matter of *has a value* alone; the other kinds pass it by.

### 5.3 Values

Values are compared as what they are: numbers as numbers, dates as moments, text as text. A rule that does not fit its layer fails by itself, with the reason, and the others go on. A pattern is matched without backtracking, so that no pattern can hold the server.

### 5.4 Shapes

Shapes are compared by the geometry engine in its own process ([ADR-022](ADR-022-geometry-server.md)), some hundred near ones at a time, moved to metres about their own place. Distances and sizes are therefore in metres whatever the layer is stored in. Within one group the scale is taken to be the same everywhere; this is not a survey.

Two things that touch do not overlap, and 1 mm is no overlap. At most 300,000 shapes of a layer are compared, and 2,000,000 values; past that the rule says so and asks which features it is about.

### 5.5 Runs

A run is asked for or comes by the clock: every day, on a day of the week or of the month, at an hour in a time zone that is kept with it. One run at a time on a site. **It reads with the rights of whoever saved the check last**, and never of whoever pressed the button: otherwise a check that is shared would show its reader what they may not open. Whoever may no longer sign in, and a check that came by a collaboration or a restore, runs nothing until somebody saves it.

A run takes at most 10,000 findings of one rule and says when there were more; then nothing of that rule is closed, because what was cut off is not known to be gone. A run whose server stopped is begun again, three times at most. The last runs are kept with what each rule came to.

### 5.6 Being told

Whoever a finding is given to is told as of any task. A run that gives many at once tells each person once, with the number.

### 5.7 The page

Studio has a gallery of checks, and a page for each with its findings, its rules and its history. Findings are a list with a map, filtered by how they stand, rule, severity and person, and given or kept as right one by one or together. One finding shows the features themselves as they are now, and where they meet, with a link to Map Viewer at the place. A rule is written in a window that asks only what its kind needs and can be tried before it is saved.

Findings name people and features, so the page is for signed-in members. Sharing a check offers to share its findings in the same way.

### 5.8 Choices that were ours — INFERRED, for the owner to confirm

(a) A finding is a feature of a hosted layer and a task of a map, not a row of a table of ours.

(b) A run has the rights of whoever saved the check last.

(c) *Right as it is* is kept for one finding, not for the feature: another rule may still find it.

(d) A finding marked as corrected is believed until the next run, which closes it or opens it again.

(e) 1 mm is no overlap, and lines meet only where they touch unless the rule says how near.

(f) A new finding is given to nobody until the check says to whom.

### 5.9 Not done

- Gaps between areas that should meet.
- Layers whose features have no whole number for an id.
- How large an overlap is, in the finding.
- Correcting by itself. A check says what is wrong and never changes the layer it looks at.
- Refusing an edit that breaks a rule as it is made. A field's list and a form do that for values.
- ArcGIS Data Reviewer's own checks and its REST interface. The item type is ours.

## 6. Consequences

**Positive.** A fault goes from being found to being corrected without leaving the product: found at night, on the phone in the morning, closed by the next run.

**Negative.** One more kind of item, and one more thing that runs in the background and reads whole layers.

**State.** Migration 181: two tables, `quality_check` (who saved a check and when it runs next) and `quality_run`. The check is an item's content; its findings are in a hosted layer, which stays when the check is deleted.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-022 (the geometry process), ADR-286 (tasks of a map), ADR-400 (notices), ADR-401 (tasks in the field app).

## 9. Revisit triggers

- A check whose run is longer than the time between two runs.
- Somebody needs gaps, or more than 300,000 shapes at once.

## 10. Conditions

1. Every kind finds planted faults and no others, and a second run closes, keeps and reopens as §5.1 and §5.5 say. **DISCHARGED 2027-01-02** (§4).
2. A design review of the page in English, Turkish and Arabic, at a desk and on a phone, with no critical or serious finding open. **DISCHARGED 2027-01-02**: one review, nothing critical, five serious findings and eight minor ones, all corrected and measured again in the three languages at 1280 and 390 pixels. What it changed: a finding says what is wrong beside the rule, which says what ought to be; counts are of findings, and of pairs where a rule is about two features; a condition that cannot be read is refused beside its own field, also on saving.
3. A check of a layer somebody works with, by the people who know it. Needs the owner.
4. The owner confirms §5.8.
