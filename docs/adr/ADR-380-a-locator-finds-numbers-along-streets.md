# ADR-380 — A locator finds numbers along streets, and where two streets meet

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on the operations and their parameters (read from ArcGIS's public pages) · `MEDIUM` on the numbers and choices of §5.7, which are ours |
| **Decided** | 2026-12-29, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.7 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | [ADR-326](ADR-326-a-point-address-locator-built-from-the-customers-own-layer.md) §5.8 in part: street ranges and intersections are in |
| **Superseded by** | — |

---

## 1. Context

ADR-326 builds a locator from a layer of address points. Many agencies do not have a point for every door. They have street centrelines
with the first and last house number of each side, which is the data that ArcGIS's *Street Address* role reads. ADR-326 §5.8 left that out
because the owner chose points. The owner's instruction of 2026-12-27 covers every row of
[the 12.2 comparison](../research/enterprise-12-2-gap.md), and this is one of them.

## 2. Alternatives considered

### Alternative A — generate address points from the ranges, and keep one engine

It needs no new code in the index. It multiplies the data by the numbers on each segment, invents an address for each number that may not
exist, and calls the result a point address. A client could not tell a surveyed door from a guess.

### Alternative B — a second kind of locator, for streets alone

It is a smaller change. An agency that has both layers would have two locators and would have to ask both and compare their scores. ArcGIS has
one locator with several roles for that reason.

### Alternative C (chosen) — one index with two sources, either of which may be left out

## 3. Counterarguments to the preferred option

- **The position is a guess.** Numbers are not spaced evenly. The answer says so: its `Addr_type` is `StreetAddress`, never `PointAddress`, and
  it carries the range that it was put on.
- **The form is longer.** A street layer has up to fifteen roles. Six of them are behind a disclosure, and field names that ArcGIS, TIGER, NENA
  and Turkish data use are matched for the reader.

## 4. Evidence

`benchmarks/locator-index -- --streets`, made-up streets on a grid, Release, this machine, 2026-12-29:

| Segments | Intersections | Build | Managed heap | Number, p50 / p95 | Intersection, p50 / p95 | Reverse, p50 / p95 |
|---|---|---|---|---|---|---|
| 490,050 | 245,025 | 3.4 s | 81.0 MiB | 2.8 / 8.7 ms | 20.3 / 22.9 ms | 0.16 / 0.24 ms |
| 985,608 | 492,804 | 6.5 s | 161.9 MiB | 4.0 / 9.1 ms | 34.4 / 38.4 ms | 0.19 / 0.26 ms |

All 1,200 questions of each run were answered with the kind that was asked for. The ArcGIS API for Python's `geocode`, `batch_geocode`,
`reverse_geocode` and `suggest` read a locator of both sources on 2026-12-29.

## 5. Decision

### 5.1 What a locator is made from

A definition has a point source, a street source or both. A street source is a line layer and a field map. `street` is needed. The ranges are
`fromLeft`, `toLeft`, `fromRight` and `toRight`, each side with both ends or neither. A layer with one range for both sides maps it as the left
one, and then nothing of the right side alone can be mapped. `parityLeft` and `parityRight` say odd, even, both or none; without them the ends of
the range say it. `neighborhood`, `district`, `city` and `postal` are of both sides, and each has a field of its own for the right side where the
data has one. A definition of points alone is written as before, so locators made by an earlier version need no change.

### 5.2 A segment and its sides

A side's range runs in the direction of the line and may go down. Left and right are those of the line as it is drawn. A number is put at its
part of the line's length, 6 metres to its side, and at least 8 metres (or a tenth of a short segment) from the segment's end, so that it
does not fall in the junction.

### 5.3 What the index holds

The index of ADR-326 also holds segments, their sides and the places where streets of different names share an end or a vertex. Streets of
the two sources with the same name and places are one street. The ceiling on rows, the rebuild after an edit, the stamp and the file on disk
are ADR-326's, for both layers together.

### 5.4 Which answer comes first

A number with a point of its own is answered from the point, and not from the range too. A number inside a range of its parity is a
`StreetAddress` with the whole score. Inside a range of the other parity it loses a fifth of the number's weight. Past the end of a range by no more than
the range is long, and never by more than 100, it is a `StreetAddressExt` at that end with half of the weight; `matchOutOfRange=false`
leaves it out. With `interpolatePointAddress=true`, a number between two points of the same street and parity is a `PointAddressInt` between
them, which comes in place of the range's answer.

### 5.5 Intersections

Two street names with a connector between them (`&`, `@`, `|`, `+`, `and`, `at`, `ile`, `ve`) find a `StreetInt`. The service document names the
connectors and the fields of an intersection. Lines have to meet: streets that only come near each other (ArcGIS's *virtual* intersection) are not
found, so `excludeIntersectionType=virtual` is accepted and changes nothing.

### 5.6 The operations and Studio

- Candidates carry `AddNumFrom`, `AddNumTo`, `AddRange`, `Side`, `StName1` and `StName2`.
- `category` also takes *Intersection*.
- `reverseGeocode` answers a point within 50 metres, else the number of the nearest street's side. `featureTypes` takes `PointAddress`,
  `StreetAddress`, `StreetInt` and `StreetName`; one type alone is looked for within 500 metres, as the reference does. Another type is
  refused by name.
- `POST /content/locators` and its update take `streets` beside the point source, and need one of the two.
- Studio's *New locator* has one part for each source. The notice about sharing speaks of the source that the fewest people can open.

### 5.7 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) The 6 and 8 metres of §5.2, which ArcGIS leaves to who makes the locator. (b) The weights and the limits of §5.4. (c) An interpolated point
comes in place of the range's answer, since the reference calls it the more exact one. (d) A point of the same number and street within 500 metres
makes the range's answer give way, whatever each layer calls the places around it. (e) `ile` and `ve` are connectors in every locator.
(f) Reverse geocoding prefers a point within 50 metres to a nearer street. (g) `interpolatePointAddress` is off when it is not sent.

### 5.8 What it does not do

Virtual intersections, distance markers, street names with alternative names in a second table, a zone locator, points of interest, and a composite of
several locators. `preferredLabelValues`, `returnMatchNarrative`, `searchWithin` and paging of candidates are refused by name, as ADR-326 §5.6 refuses
them.

## 6. Consequences

**Positive.** An agency with centrelines and no address points has a locator, and one with both has one answer for each address.

**Negative.** An index over streets takes about 170 bytes of memory for each segment.

**State.** The definition is in the locator's item, as before, with version 2 when it has streets. The index is node-local, in memory and in
the file that ADR-326 §5.3 describes, and is made again from the layers.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-258 (the service and its shapes), ADR-326 (the index, its score and its item).

## 9. Revisit triggers

- An agency's street data gives ranges in another form, such as a table of numbers for each segment.
- The memory of a national street layer is more than a node has to spare.

## 10. Conditions

1. **Tested.** Unit tests for ranges, parity, sides, intersections and reverse geocoding, and tests of the service's parameters and refusals.
   *(**DISCHARGED 2026-12-29**: `StreetRangeTests` in Graticula.Core.Tests, the street tests of `LocatorServiceTests` in Graticula.Host.Tests and of
   `tests/studio-js/locator-studio.test.js`.)*
2. **Measured.** Build time, memory and latency over about a million segments. *(**DISCHARGED 2026-12-29**: §4.)*
3. **Reviewed.** The locator form and item page pass the interface review (ADR-034). *(**DISCHARGED 2026-12-29**: 4 major and 9 minor
   findings, all repaired in the same round. A layer the editor can no longer see is kept in the form by name and refused until it is
   replaced or left out; an error goes when either field of its rule is mended; every way out of a changed form asks; the sharing notice is
   whole sentences in each language; and the question before making a locator public names every layer strangers cannot open.)*
4. **Real data.** The first answer for a sample of addresses over a real agency's centrelines is compared with that agency's own points.
   **DISCHARGED 2026-12-31.** San Francisco's open data: its 16,378 active street segments, published here and made into a
   locator over their left and right address ranges, asked for 3,000 addresses drawn at random (fixed seed) from the city's
   219,319 distinct ones. All 3,000 were answered, 2,997 of them as a street address; 2,964 (98.9 %) stood on the very
   segment the city's own record names for the address. From the city's own point — which is on the building, not the street
   — the answer was 22 m away at the median, 34 m at the ninetieth percentile, 45 m at the ninety-fifth and 101 m at the
   ninety-ninth. With the postal code given the figures are the same (99 m at the ninety-ninth). Of the 44 not on the
   segment or more than 150 m off, most are numbers the city's own ranges do not hold, and the two furthest are streets the
   centrelines lack, answered with a score under 65. **What the first run found, repaired the same night:** three addresses
   on *Lane Street* had no answer, because *Lane* was read as a street type and the street had no name left; a match written
   as `… ST NORTH` put its number last; and the city's GeoJSON was refused at import for naming its reference (CRS84), which
   is the one GeoJSON has. The data stays off this repository.
