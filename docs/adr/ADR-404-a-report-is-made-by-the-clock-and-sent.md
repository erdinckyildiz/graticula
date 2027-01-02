# ADR-404 — A report of layers and maps is made as a PDF, by hand or by the clock, and sent by mail

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2027-01-02 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

The owner asked for everything on the list of 2027-01-02 (*"Hepsini yapalım"*). Scheduled reports are the fifth item and the end of its chain: a problem is found, becomes a task, is corrected in the field, and somebody who never opens Studio hears of it.

What was there reports one thing at a time. A dashboard is looked at, not sent. A form's Feature Report ([ADR-361](ADR-361-studio-runs-and-builds-web-experiences.md)) is about one record. A printed map is one page that somebody asks for.

## 2. Alternatives considered

### Alternative A — a picture or a print of a dashboard, by a browser on the server

**For.** Nothing new to design, and people have dashboards. **Against.** It needs a browser beside the server, which is a large program that runs pages. A screen cut into pages has tables that scroll and text that cannot be selected.

### Alternative B — a template in Word, filled in

**For.** Full control of the look. Forms do it that way. **Against.** Charts and maps cannot be written in a template, and turning the result into a PDF needs an office program on the server.

### Alternative C (chosen) — parts one under the other, set on pages by the server itself

**For.** The server already reads the layers with somebody's rights and draws the maps, and it writes PDF with the library that draws them. Text stays text. Nothing is installed. **Against.** §3.

## 3. Counterarguments to the preferred option

- **The look is ours.** There is one layout. No logo, colour or column of one's own (§5.8).
- **A report can be assembled twice, as a dashboard and here.** A dashboard can be taken over as a beginning; afterwards the two are separate.
- **What is sent is out of our hands.** A reader of the mail sees what its author may see, and it cannot be taken back. That is what sending is. It is said on the page, and an address outside needs an administrator's yes first.

## 4. Evidence

Measured 2027-01-02 on a development machine against PostgreSQL 16 with PostGIS.

| Claim | Evidence |
|---|---|
| A report with every kind of part is made, kept and sent | 24 checks against a running server with a mail server that catches: made by hand, sent to members, sent outside only where it is allowed, held back with nothing to show, made by the clock, failed with its reason |
| It is quick | nine parts on four pages in one to three seconds, the map's ground included |
| It reads right in every language | the same report in English, Turkish and Arabic, the last set from right to left |
| A line in two directions is in order | unit tests of the bidirectional algorithm's cases that a report has |

Unit tests: `AReportSaysWhatItShowsTests`, `AReportIsSetOnPagesTests`, `ALineInTwoDirectionsIsOrderedTests`, `scheduled-report-core.test.js`.

## 5. Decision

### 5.1 An item

A **Scheduled Report** is an item like any other: owned, shared, copied, moved. Its content is JSON: its parts, its pages, when it is made and to whom it is sent. It is checked when it is saved, and what is wrong is said in a sentence. At most 40 parts.

It is for signed-in members, also when its item is shared with everybody: it shows what its author may see.

### 5.2 Parts

Seven kinds. **Numbers**: a count, total, average, smallest or largest, up to several in a row. **Chart**: bars, columns, a line or a pie, by a field's values or over time. **Table**: up to 500 records and 15 fields. **Map**: a web map as it opens. **Data quality**: what a check's last run came to ([ADR-403](ADR-403-layers-are-checked-against-rules.md)). **Text**, and a **new page**.

A part that reads a layer may be about some of its records, and about a time counted back from the day the report is made: the last day, 7 days, 30 days or year. Which records is chosen as a field, a comparison and a value, or written as a condition; a data quality rule asks for its features in the same way. Codes are written as their names, those of a layer's subtypes included, and are not offered for a total or an average.

A dashboard can be taken over: its numbers, charts, tables and maps become parts, in the order they are read in. What has no counterpart is listed by name with the reason, before anything is added.

### 5.3 Drawing

The pages are A4, A3 or Letter, upright or on their side. They are composed in the core, and drawn by the library that draws maps, behind a port. Numbers, dates and words follow the organization's language, and Arabic is set from right to left. A table repeats its head on every page, and a last row does not stand alone on one; a table of up to eight rows is not cut.

A chart with a title of somebody's own says under it what it counts or adds up. A day, month or year that is not over yet is drawn lighter, and said. A map has a scale bar, and what its symbols stand for is written under it unless that is turned off.

A map is drawn by the server's own printing. Where its basemap is OpenStreetMap, the ground is **OpenStreetMap's own tiles**, which the server now fetches: from one address that nobody can choose, named as ours, two at a time, at most 80 for one picture, kept a week, and credited. A server that reaches no other draws the map without a ground, says so, and does not try again for ten minutes. Other basemaps of the map are drawn where they are services of this server. The same ground is under the maps of a form's Feature Report and of print.

### 5.4 Making one

A report is made when somebody asks or when its time has come: every day, on a day of the week or of the month, at an hour in a time zone that is kept with it. One at a time on a site. What ADR-403 §5.5 says of a check holds here by the same code: **it is made with the rights of whoever saved it last**, and a copy that came by a restore or a collaboration does nothing until somebody saves it.

A part that cannot be read says so in its place, and the rest is made. Where none can be read, the report has failed: nothing is sent, and whoever saved it is told.

The last twelve PDFs are kept, and the last hundred entries of the history. A report over 20 MB is not kept and says what to do about it.

### 5.5 Sending

To members, to groups, and to addresses of people who are not members. Groups are read on the day. Each member gets a mail with the PDF, in the organization's language, and a line in the bell. A member who has no address here, or has turned reports off, gets no mail. A mail holds at most 10 MB; a larger report goes as a link, which only members can open.

**Addresses outside are refused until an administrator allows them** under *Organization › Settings › General*. Such a mail has no link to Studio, and names who sends it.

A report may hold itself back when there is nothing to show. One that is asked for by hand is sent at most ten times a day.

### 5.6 The page

Studio has a gallery of reports, and a page for each with the reports made, its contents and its sending. A part is written in a window that asks only what its kind needs, and the pages are shown beside the contents as they would be now. Before sending, the page says how many it reaches, and who is not reached and why.

### 5.7 Choices that were ours — INFERRED, for the owner to confirm

(a) A report is an item of its own, and not a setting of a dashboard.

(b) It is made with the rights of whoever saved it last, and everybody who gets it sees the same.

(c) Addresses outside the organization are off until an administrator allows them.

(d) The server fetches OpenStreetMap's tiles for maps in reports and prints. Until now only browsers did.

(e) A report with a part that failed is still sent, with the reason in its place.

(f) Twelve PDFs are kept, in the database.

### 5.8 Not done

- A logo, colours or a layout of one's own.
- Excel or CSV beside the PDF.
- One report for each district, with one run.
- Feature collections and sketches of a web map: the print does not draw them, and the report says so.
- A tagged PDF. Its text can be selected and searched, but a screen reader gets no headings or tables.
- Time zones per reader: every date is in the report's own zone.

## 6. Consequences

**Positive.** People who have no account and open no map get the numbers on the day they need them. Nothing is installed for it.

**Negative.** One more thing that sends mail, and the first time the server itself asks OpenStreetMap for something. A backup holds the kept PDFs.

**State.** Migration 182: two tables, `report_plan` (who saved a report and when it is made next) and `report_run` (the history, and the PDF while it is kept). A mail that carries a report names its run, and not the file. The mail setting has one more value, whether addresses outside are allowed. Tiles are kept in memory and nowhere else.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-400 (mail and notices), ADR-403 (data quality, and the runs they share), ADR-353 (dashboards).

## 9. Revisit triggers

- OpenStreetMap asks for less use, or an organization needs a ground without it.
- Somebody has to have a PDF that a screen reader can read.
- A report regularly exceeds 10 MB.

## 10. Conditions

1. A report with every kind of part is made by hand and by the clock, sent to whom it says and to nobody else, and says why when it cannot be made. **DISCHARGED 2027-01-02** (§4).
2. A design review of the page and the PDF in English, Turkish and Arabic, at a desk and on a phone, with no critical or serious finding open. **DISCHARGED 2027-01-02**: one review, nothing critical, nine serious findings and fourteen minor ones, all corrected and measured again in the three languages at 1280 and 390 pixels. What it changed: a filter is chosen and not only written; a map has a legend and a scale bar; a chart says its measure; a part whose layer is gone can still be changed; a report made by the clock and sent to nobody says so; a page of the preview opens at the size it is read in.
3. A report somebody reads is sent through a real mail server for some weeks. Needs the owner.
4. The owner confirms §5.7.
