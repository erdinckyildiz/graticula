# ADR-390 — A publish request declares its fields' types

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `HIGH` |
| **Decided** | 2026-12-29 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

A published GeoJSON or CSV column gets its type from its values. GeoJSON has no date type, so a date became text, and a
column with no value at all became an integer. Neither can be seen in the file: the program that wrote it knows.

The RustGIS extension publishes GeoJSON and knows the types. A file geodatabase's dates already keep their type, because
its reader says which columns are dates (`DeclaredFields`, 2026-11-20). GeoJSON had no way to say it.

~~**INFERRED:** the owner asked on 2026-12-29 that the extension leave nothing out, not for this. It is the author's reading.~~
**Confirmed by the owner 2026-12-29** (*"üç sunucu değişikliğini de onaylıyorum"*).

## 2. Alternatives considered

### Alternative A — read `publishParameters.layerInfo.fields` (chosen)

**Argument for.** It is where ArcGIS's own publish takes a file's field types, as its `analyze` answers them, so a client
written for ArcGIS already sends it.

**Argument against.** None found.

### Alternative B — take every ISO 8601 text as a date

**Argument for.** Nothing has to be sent.

**Argument against.** A code or a version that looks like a date would change type, and nobody asked for it. The test
`An_undeclared_column_of_date_text_stays_text` refuses the same guess for OGR's text.

## 3. Adversarial analysis

A declaration can be wrong. A type that the column's values do not all have is not taken, and the column is created as if
nothing had been said, so a wrong declaration loses no value and refuses no file.

## 4. Benchmarks

None. The declaration is read once for each publish and compared by name.

## 5. Decision

1. `layerInfo.fields` of `publishParameters`, `[{"name", "type"}]`, declares types. `esriFieldTypeDate` and
   `esriFieldTypeDateOnly` make a date column, `esriFieldTypeDouble` and `esriFieldTypeSingle` a double,
   `esriFieldTypeString` a text. Names are the file's own.
2. A declared date is read from ISO 8601 or from OGR's text. One with no zone is UTC, as everywhere here (ADR-077 §10).
3. Integers are not declared. The values say whether 32 bits are enough.
4. Everything else in `layerInfo` is passed over, as before (ADR-257 §5).

## 6. Consequences

**Positive.** A date published from a desktop is a date: it can be filtered by range and shown in the reader's words.

**Negative.** Dates that a source keeps as milliseconds are still integers.

**State.** None of its own. A column's type is the hosted table's.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-257 (the portal's publish), ADR-083 (dates a reader declares).

## 9. Revisit triggers

- A client declares a type that is not in §5.1 and is surprised by the result.
