# ADR-326 — A point-address locator built from the customer's own layer

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — the wire format is ADR-258's, already read by the Maps SDK and the ArcGIS API for Python; the engine behind it is new, and its numbers are in §4 only once condition 1 has run |
| **Decided** | 2026-12-08, by owner decision. Asked how band 2's own locator should be built, the owner answered *"Nokta adres bulucu, kendi katmanından"* — a point-address locator, from one's own layer: a `GeocodeServer` built from a hosted or registered layer of address points by mapping its fields. **That it is a point-address locator over the customer's layer, served beside Photon and not replacing it, and that street-range interpolation is not built, is the owner's.** The store, the index, the normalisation, the score and every point marked INFERRED (§5.9) are this ADR's. |
| **Supersedes** | — (**reopens [Q-84](../open-questions.md)** and amends [v1-scope](../v1-scope.md) §3d, §5.8 below; the registers are amended by the lead, not here) |
| **Superseded by** | [ADR-380](ADR-380-a-locator-finds-numbers-along-streets.md), for §5.8's street ranges and intersections |

---

## 1. Context

[Q-84](../open-questions.md) asked in 2026-08 whether Graticula builds a geocoder, and recommended *our engine over the
customer's own reference data* — Esri's address-locator model, the one that works air-gapped and the one an ArcGIS shop
already knows. [v1-scope](../v1-scope.md) §3d deferred it. [ADR-258](ADR-258-an-optional-photon-adapter-behind-geocodeserver.md)
then took the other half — an optional Photon over OpenStreetMap — and said in so many words that Q-84's locator *"stays
a separate, later decision"* and that its port, `IGeocoder`, is *"the seam Q-84's own locator would plug into"*.

ADR-258's measurement ([photon-turkiye-2026-11-02.md](../research/photon-turkiye-2026-11-02.md), linked from Q-226) is
the reason this matters: in Türkiye Photon finds places, streets and districts well and **house numbers only where
OpenStreetMap has them, which is sparsely**. A municipality, a utility or a cadastre asking *where is Atatürk Caddesi
No:12/A* has the answer in its own address-point table (the national address database's *numarataj* is exactly that
shape: one point per door, with its mahalle, street, door number and the ilçe and il above them) and no locator that
reads it. ArcGIS's answer to that customer is *Create Locator* with the *Point Address* role over their own feature
class. This ADR is that, for a hosted or registered point layer on this server.

The owner's decision on 2026-12-08 (band 2, group 4, decision 4) reopens Q-84 with the shape it recommended, narrowed
to points: **no street-range interpolation** — the owner did not choose it — and no intersections.

## 2. Alternatives considered

### Alternative A — no own locator; Photon only (ADR-258 as it stands)

**Argument for.** One engine to operate, already measured, already read by the SDK and the Python API. A customer can
import their addresses into a Photon index of their own.

**Argument against.** A Photon import takes OpenStreetMap's data model (Nominatim's dump), not a feature class; a
customer would have to turn their table into OSM-shaped JSON, run a Java import and run a Java service, and then
re-import on every edit. It is the opposite of *pick the layer, map the fields*. It also leaves the air-gapped customer
with nothing until they run a second engine, and §6 makes the baseline `graticula → PostgreSQL` complete.

### Alternative B — the index in the platform store: tables and `pg_trgm`

**Argument for.** Survives a restart without a rebuild, shared by every node of a site, and PostgreSQL's trigram index
is fuzzy matching already written.

**Argument against.** It needs a migration, an extension (`pg_trgm`) the baseline does not require, and the matching
would be split between SQL (candidate generation) and .NET (Turkish normalisation, scoring) — the normalisation has to
happen before the trigram index sees the text or *Kızılay* and *KIZILAY* are different trigrams under the database's
collation. A registered layer may also sit in another database (Oracle, SQL Server, DuckDB), so the store would hold a
copy of the customer's addresses either way. Condition 1 measures whether memory is the problem this would solve.

### Alternative C — an external search engine (Elasticsearch, Pelias, Typesense)

**Argument against.** Every one is a service beyond §6, and ADR-258 §2 already turned Pelias down for the same reason.

### Alternative D (chosen) — an in-memory index built in this process from the layer's rows, behind `IGeocoder`

A locator is an item; its index is built from the layer on the first request and rebuilt when the layer's rows change;
the matching is ours, in .NET, Tier 1 (CLAUDE.md §4).

## 3. Counterarguments to the preferred option

- **Memory is per node and per locator.** A site of three nodes holds three copies, and ten locators of a million points
  hold ten indexes. Condition 1 measures one; there is no eviction yet ([D-525](../architecture-debt.md)).
- **A restart costs a rebuild** on the first request to each locator — seconds for a million points (condition 1) — and
  that first request waits for it. A later rebuild does not: the old index answers while the new one is built (§5.3).
- **A registered layer's edits are not seen.** Its table is written in its own database by whoever owns it, which this
  server never sees (the same reason a layer's `editingInfo` is hosted-only). A registered locator is rebuilt on an age
  limit and on request, so it can be up to that age behind ([D-526](../architecture-debt.md)).
- **The score is ours, not Esri's**, as ADR-258's is. A client that tuned its automatic-match threshold on the World
  locator will see different numbers. §5.5 says what each number means, and condition 3 measures how often the first
  candidate is right.
- **The normaliser is a list of words**, and a list is never finished: *Küme Evler*, *Yolu*, *Çıkmazı*, *Geçidi*,
  *Köyü*, *Sitesi* are each a street-type word some customer's data uses. §5.4's table is the start, and it is data in
  one class, so adding to it is one line and a test.
- **A locator exposes its layer's addresses to whoever may use the locator.** A private address layer behind a public
  locator is readable one address at a time. That is the owner's choice, as a view's is, and Studio says so
  when the locator is shared more widely than its layer (§5.7).

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The wire format a GeocodeServer speaks | ADR-258 §4 and §5, read by the Maps SDK 4.30 and the ArcGIS API for Python on 2026-11-03 | [ADR-258](ADR-258-an-optional-photon-adapter-behind-geocodeserver.md) |
| `Score` is how completely the input matched; `Status` M/T/U | *"A number from 1–100 indicating the degree to which the input tokens in a geocoding request match"*; M *matched*, T *tied … has the same score as one or more*, U *unmatched* | developers.arcgis.com/rest/geocode/service-output/, read 2026-12-08 |
| `Addr_type` values | `PointAddress` *"a street address based on points that represent house and building locations"*; `Subaddress` *"a subset of a PointAddress … a house or building subaddress location"*; `StreetName` *"similar to a street address but without the house number"*; `Locality` *"a place-name representing a populated place"*; `Postal` *"a postal code"*; `StreetAddress` is the interpolated one, which is out | the same page |
| `SubAddr`, `UnitType`, `UnitName`, `StAddr` | *"the full subunit value … <subunit type> + <subunit name>"*; *"the name or number of a unit"*; *"the classification of a unit"*; *"the street address of a place, without city and region"* | the same page |
| `findAddressCandidates` parameters, `location` as a boost, `maxLocations` default 50, `distance` deprecated | the parameter table: `SingleLine`, `address`, `address2`, `address3`, `neighborhood`, `city`, `subregion`, `region`, `postal`, `postalExt`, `countryCode`, `magicKey`, `searchExtent`, `location`, `category`, `outSR`, `outFields`, `maxLocations`, `forStorage`, `matchOutOfRange`, `locationType`, `langCode`, `sourceCountry`, `preferredLabelValues`, `searchWithin`, `start`, `num`, `matchID`, `returnMatchNarrative`, `comprehensiveZoneMatch`, `returnPrimaryMatchID`, `excludeIntersectionType`, `interpolatePointAddress`, `matchIDFormat` | developers.arcgis.com/rest/geocode/find-address-candidates/, read 2026-12-08 (the first 100 000 characters; the rest was not read) |
| `reverseGeocode` parameters | `location`, `outSR`, `langCode`, `forStorage`, `featureTypes`, `locationType`, `preferredLabelValues`, `outFields`, `returnInputLocation`; *"if a single value is included, the search tolerance for the input feature type is 500 meters"*; the page names no `distance` | developers.arcgis.com/rest/geocode/reverse-geocode/, read 2026-12-08 |
| Build time and memory on ~1M address points | **979,964 generated Turkish-shaped points (81 il, seed 20261208), Release build, this machine under other agents' load: build 3.8–11.9 s; index 58.9 MiB of managed heap after a full collection, about 63 bytes a point (the layer held in both readings); 2,000 misspelled queries p50 2.1–2.5 ms, p95 5.8–6.9 ms, p99 10–14 ms, worst ~80 ms; `reverseGeocode` p50 0.003–0.006 ms.** The same layer with only a full-address field: 552.7 MiB (592 B a point), p50 12 ms, p95 32 ms, p99 328 ms, worst 1.86 s ([D-527](../architecture-debt.md)). *(2026-12-10, D-527 repaid: the same layer, 979,776 points, after a full address is held as word ids alone and its candidates are chosen by the rest of the request: **124.9 MiB (134 B a point), build 4.8–5.0 s, p50 3.7 ms, p95 8.7 ms, p99 11.4–12.0 ms, worst 121–128 ms**, first candidate acceptable 96.7–96.9 %; measured before the change on the same machine the same night: 552.7 MiB, p50 12.6 ms, p99 321 ms, worst 369 ms. The structured layer is unchanged: 58.8 MiB, p50 2.45 ms, p99 11.3 ms.)* | `benchmarks/locator-index/` (`--full-only` for the second), measured 2026-12-08 |
| Precision and recall on misspelled queries | **The first candidate is acceptable (same street, number, ilçe and il, and mahalle when one was given) for 99.4–99.7 % of 2,000 queries with one or two typing errors, misspelt or abbreviated type words and folded letters; at score ≥ 80, precision 99.4 % and recall 99.0 % (seed 7: 99.7 % and 99.6 %).** The misses left are the generator's own: it reuses a word as both a mahalle and an ilçe name, and a query that drops one cannot say which it meant. Full-address only: 96.7 %, precision 96.8 %, recall 96.0 % | the same |
| A real client uses it | **Maps SDK for JavaScript 4.30, headless Chrome (`tools/sdk-probe/geocode.html` through `drive.py`):** with only `esriConfig.portalUrl` set, `Portal.helperServices.geocode` names the locator, the Search widget's default source is it, and `suggestLocations`, `addressToLocations` (by text and by `magicKey`), `locationToAddress`, the widget's `suggest` and `search` all answer; again with the locator given by URL. **ArcGIS API for Python 2.4 (`tools/sdk-probe/python-locator.py`):** `get_geocoders` finds it, `geocode` (single line and fields), `batch_geocode` (as rows and as a feature set, `out_sr` 3857, an unmatched row `U` 0), `reverse_geocode` (plain and `feature_types="PointAddress"`) and a `Geocoder` by URL all answer. **Observed on the wire:** `geocode` sends `matchOutOfRange=True` and `locationType=street` on every call, `reverse_geocode` `locationType=street`, `batch_geocode` both and `langCode` — so the first version, which refused both by name, refused this client outright (§5.6) | 2026-12-08, against the fixture of `tools/sdk-probe/locator-fixture.py` |

## 5. Decision

**A locator is an item made from a point layer and a field map, served as a `GeocodeServer` at
`/rest/services/locators/{item id}/GeocodeServer` by the same endpoints that serve ADR-258's Photon service, over an
in-memory index of the layer's points that this server builds, keeps and rebuilds itself.**

### 5.1 What a locator is

- **A document (ADR-188) of a new kind, `locator`**, whose ArcGIS item type is `Geocoding Service` and whose content is
  its definition as JSON. Its owner, sharing, groups, protection, folder and recycle bin are a document's, as a 3D
  object layer's are (ADR-280). Made by the server, never uploaded.
- **The definition** names the source layer — folder, service, layer index — and maps the layer's fields to roles:

  | Role | ArcGIS field it fills | Turkish data |
  |---|---|---|
  | `houseNumber` | `AddNum` | kapı no |
  | `street` **(required)** | `StName` | cadde / sokak / bulvar |
  | `neighborhood` | `Nbrhd` | mahalle |
  | `district` | `District` | ilçe |
  | `city` | `City` | il |
  | `postal` | `Postal` | posta kodu |
  | `unit` | `UnitName`, `SubAddr` | daire / iç kapı |
  | `fullAddress` | matched as an alternative line, never displayed | açık adres |

  `houseNumber` or `fullAddress` must be mapped too — a point-address locator with neither is a street locator, which
  §5.8 leaves out. A mapped field must exist in the layer; the layer must be a point layer. The roles and the ArcGIS
  fields they fill are INFERRED (§5.9 (1)): Esri's Turkey data puts the ilçe in `City` and the il in `Region`; here the
  roles say what they are and fill ADR-258's columns, so a candidate reads the same from either engine.
- **Made** by `POST /content/locators` (`title`, `folder`, `service`, `layer`, `fields`), by a member with the
  content-create privilege who may read the source layer; private to its maker. **Read** by `GET
  /content/locators/{id}` (the definition and the index's state); **rebuilt** by `POST /content/locators/{id}/rebuild`
  (its owner or an administrator); deleted, shared and moved as any document is. **Changed** since 2026-12-09 by
  `POST /content/locators/{id}` with the same body as making one — its layer, its fields, its title — by its owner or an
  administrator, accepted by the same rule, keeping its id, URL, sharing and place in the order, and rebuilding its
  index at once ([D-528](../architecture-debt.md), repaid); Studio's item page has *Edit fields*, which opens the New
  locator form filled in.

### 5.2 The service

- **At `/rest/services/locators/{id}/GeocodeServer`**, with the five resources of ADR-258 §5.3: the service,
  `findAddressCandidates`, `suggest`, `reverseGeocode`, `geocodeAddresses`. The literal folder `locators` outranks the
  catalogue's `{folder}` route, as `meshes` does (ADR-280). Sharing is the item's, checked in a filter before every
  resource; a caller who may not read it gets the same 404 as a locator that does not exist, or the token challenge.
- **One surface, two engines.** `GeocodeServerEndpoints` resolves the engine per request — the configured Photon at
  `Utilities/Geocode`, the locator's index here — and every parameter is read, every answer written, by the same code.
  What differs is carried on the engine: the description, `Loc_name`, the copyright (none — the data is the customer's),
  the batch ceiling, and the parameters this engine does not implement (§5.6).
- **The engine scores.** `GeocodePlace` gains an optional `Score`; when an engine gives one, the endpoints use it, and
  when it does not (Photon), ADR-258 §5.4's coverage rule applies as before.

### 5.3 The index

- **Built in memory from the layer's rows**, read through the layer's own feature source in WGS 84, page by page.
  Strings repeated across points — a street, a mahalle, an ilçe, an il, a postal code — are held once and referred to by
  number. At most `Graticula:Locators:MaximumPoints` points (default 2 000 000); a layer with more is refused with the
  count, rather than half-indexed.
- **Keyed by a stamp**: the layer's `DataChangedAt`/`SchemaChangedAt` (migration 127 records them for every write path
  of a hosted layer) and the definition's own modification time. A request finding the stamp changed starts a rebuild.
  ~~**A registered layer has no stamp** (§3), so its index is rebuilt when older than
  `Graticula:Locators:RegisteredMaxAgeMinutes` (default 60), and on request.~~ **Amended 2026-12-10 (D-526 repaid):** a
  registered layer's stamp is its table's own version — `RegisteredTableVersion`, the table's cache validator, which on
  PostGIS is one catalogue read of PostgreSQL's write counters for the table, its file node and the statistics reset
  times, with no scan and nothing written to the customer's database (D-266). It is read on each request and before each
  build, and a moved version starts a rebuild behind the index that answers. It is late by up to ten seconds, the time
  a writing backend may take to send its counts. Where a source has no version — a view, a partitioned table, a standby,
  a provider other than PostGIS — the age limit `Graticula:Locators:RegisteredMaxAgeMinutes` (default 60) still
  decides, and `POST /content/locators/{id}/rebuild` works for all. Tested by `ARegisteredTableEditedOutsideIsNoticedTests`: an address inserted
  into a registered table by SQL is found within seconds with the age limit at an hour; without the version it is not
  found in thirty.
- **Rebuilt behind the old one**: while a rebuild runs, the previous index answers; one rebuild at a time per locator per
  node. The first build after a start has nothing to serve meanwhile and the request waits for it.
- **Per node, not shared** (§3); ~~no eviction yet ([D-525](../architecture-debt.md))~~. **Amended 2026-12-10
  (D-525):** an index nobody has asked for in `Graticula:Locators:IdleMinutes` (default 1,440, a day; INFERRED) is let
  go by the next request for any locator, which looks at most once a minute; one being built is kept until its build
  ends. A deleted locator is never asked for again, so its index goes the same way. The next request builds it again,
  as after a restart: **measured on the fixture, 100,000 registered points built in 1.26–1.66 s** (four builds, the
  server's own log; about 63 bytes a point, so about 6 MiB). Tested by `ALocatorIndexNobodyAsksForIsLetGoTests`. *(Amended 2026-12-10, D-525 repaid:)* **a built index is also kept on the node's disk**, `StatePath/locators/<id>.index`
  (`Graticula:Locators:PersistIndexes`, default on, INFERRED), written whole beside the old one and renamed into place
  after the request it answers; the first request after a start, or after an index was let go, reads it back instead of
  building when it is still the layer's — the same stamp, and for a registered table the same version, or with no version
  younger than the age limit. The file goes with its locator, with a day unasked, and, if nothing holds it, once it is
  older than the idle limit (a locator deleted while the server was down). Measured with `benchmarks/locator-index`,
  979,776 points: **56.2 MiB written in 48 ms and read back in 34–40 ms against a build of 5.4 s** (structured), **124.6 MiB
  read back in 62–71 ms against 5.6 s** (full address only), each read-back index answering 500 of 500 queries as the
  built one did — a read from the file cache, so a cold disk adds its own read time; on the fixture the 24-point locator
  was read back after a restart in 9 ms (the server's log, event 2593). Each node still keeps its own copy, in its own
  memory and its own StatePath, as §2 D chose. Tested by `ALocatorIndexIsKeptAcrossARestartTests` and
  `AddressIndexTests.An_index_written_and_read_back_answers_as_the_one_built`.

### 5.4 Normalisation, Turkish and English

One function turns a request and every indexed value into the same tokens:

1. **Case and letters folded**, Turkish-safe: `İ`, `I`, `ı` and `i` all become `i` — so *ISPARTA*, *Isparta*, *İSPARTA*
   and *ısparta* are one word whichever casing rule produced them — and a combining dot above (U+0307, what *İ* leaves
   after a culture-unaware lower-casing) is dropped. Then ç→c, ğ→g, ö→o, ş→s, ü→u, â→a, î→i, û→u and the accented Latin
   letters ADR-258's table folds, so a query typed without Turkish letters matches.
2. **Punctuation is a space**, except `/` and `-` inside a house number.
3. **Words that name a kind of thing become one token each**:

   | Token | Turkish | English |
   |---|---|---|
   | `cad` | Cadde, Caddesi, Cad., Cd. | — |
   | `sok` | Sokak, Sokağı, Sok., Sk. | — |
   | `mah` | Mahalle, Mahallesi, Mah., Mh. | — |
   | `blv` | Bulvar, Bulvarı, Blv., Bulv. | Boulevard, Blvd |
   | `meydan` | Meydan, Meydanı, Myd. | Square, Sq |
   | `st` | — | Street, St |
   | `ave` | — | Avenue, Ave, Av |
   | `rd` | — | Road, Rd |
   | `dr` / `ln` | — | Drive, Dr / Lane, Ln |
   | `no` *(marker)* | No, No:, Numara, Nr | No, Number, # |
   | `apt` *(building name; a unit when a number follows)* | Apartman, Apartmanı, Apt., Ap. | Apartment, Apt |
   | `kat` *(floor, dropped with its number)* | Kat, K: | Floor, Fl |
   | `daire` *(unit marker)* | Daire, D: (with a number) | Unit, Suite, Ste |

4. **House numbers in one form**: `12/A`, `12A`, `12-A` and `12 A` (a single letter after a number) are `12a`; `12/3`
   stays `12/3`. A number after `no` is the house number; a number after `daire`, `unit`, `#` or `apt` is the unit; a
   number after `kat` is a floor and is dropped; a five-digit number that is a postal code in the index is the postal
   code; otherwise the first number left is the house number.

### 5.5 Matching and the score — INFERRED

- **Words are matched fuzzily against the index's vocabulary**: exactly; as a prefix (the last word of a request, which
  is how type-ahead finds *Atatü*); or within an edit distance with transpositions — none for words of up to three
  letters, one up to five, two from six. A fuzzy match counts less than an exact one: `1 − 0.15 × distance`.
- **Candidates are streets** (a street name within its mahalle, ilçe and il) that share a matched word with the request,
  and, when no street does, **localities** (a mahalle, ilçe, il or postal code).
- **Score = 100 × matched ÷ (asked + missing)**: *matched* is the weight of the request's parts the candidate carries,
  each multiplied by how well it matched; *asked* is the weight of every part of the request; *missing* is the weight of
  the candidate's street-name words the request did not mention. Weights: a street-name word 1, a street-type word 0.25,
  a mahalle, ilçe, il or postal word 1, the house number 1.5, a unit 0.5. A request whose every part is in the candidate
  and that leaves nothing of the street unsaid scores 100.
- **The house number** decides the kind: the same number → `PointAddress` at that point (`Subaddress` when a unit is
  mapped and the request's unit matches a point at that number); the same number without its letter (`12` for `12A`) →
  `PointAddress` at 0.8 of the number's weight; no such number → `StreetName` at the street's middle address point, the
  number unmatched. No number asked → `StreetName`. A locality is placed at the mean of its points.
- **Ties**: the higher score first, then `PointAddress` before `StreetName` before `Locality`, then the one nearer the
  request's `location`. `Status` is `M`, or `T` where the next candidate has the same score, or `U` at 0, as the
  reference defines them.
- **`fullAddress`**, when mapped, is read **only for a point with no street**: such a point is found through the rarest
  word of the request in its full address and scored on the words it shares, each word of the full address the request
  left unsaid costing 0.25. It was first a second line for every point, the better of the two counting; measured on
  980,000 points that cost 559 MiB and a p99 of 330 ms for a match the structured fields already made, so a layer with
  both pays nothing for it now. ~~A layer with only a full address pays it ([D-527](../architecture-debt.md)).~~ *(Amended 2026-12-10, D-527
  repaid:)* a full address is held as its word ids alone, flat — no word records, no strings of its own, no array per
  address — and its candidates are the addresses carrying the request's rarest anchoring word, judged by the length of
  its postings before any set is gathered; past 2,000 of them, those the most of the request's other words (the house
  number among them) agree with are scored, as for streets, where an arbitrary 20,000 were. A layer with only a full
  address costs about twice a structured one, 134 bytes a point, with the same p99 (§4).
- **A street-type word misspelt** (*Cadesi*, *Swkak*, *Bulvrı*, *Streeet*) is still the type, when it is within the
  fuzzy distance of one and is not a word of the index's own vocabulary (*Sakarya* is not *sk*). INFERRED (§5.9 (9)).
- **Up to three words before a street-type word are the street's**: a match of one of them to a locality word counts
  0.85 of its weight, so *Ankara Caddesi* is a street before it is a city. INFERRED (§5.9 (9)).
- **A street with the number asked also answers its own `StreetName` candidate**, below the point, so `category=Street
  Name` finds something and the client sees both. INFERRED (§5.9 (10)).

### 5.6 The operations, and what is refused by name

ADR-258 §5.3's parameters, with these differences for a locator:

- `findAddressCandidates`: `SingleLine` or the address fields (`address`, `neighborhood`, `city`, `subregion`, `region`,
  `postal`), `outFields`, `maxLocations`, `location` (a boost: ties go to the nearer, §5.5), `distance` (ADR-258's boost
  radius — deprecated by Esri, kept because it is ours already), `searchExtent` (a filter), `outSR`, `magicKey`,
  `category` (only `Address`, `Point Address`, `Subaddress`, `Street Name`, `Postal`, `Populated Place` find anything
  here), `langCode` (one language: the layer's), `forStorage` (accepted: it is a billing flag, and nothing is billed).
- `suggest`: `text` (the last word a prefix), `maxSuggestions`, `location`, `searchExtent`, `category`.
- `reverseGeocode`: the nearest address point within `distance` metres (default 100, at most 50 000), `outSR`,
  `featureTypes` (empty or `PointAddress`, the one kind there is), `returnInputLocation`.
- `geocodeAddresses`: as ADR-258 §5.8, at most `Graticula:Locators:MaxBatchSize` records (default 1000), each the best
  candidate; no engine to be down, so no 503 from it.
- **Accepted with any value, because neither changes what single address points answer**: `matchOutOfRange` (what to
  do with a number outside a street range — there are no ranges) and `locationType` (rooftop or street-side — each
  address has one point). Both were refused by name in the first version; the ArcGIS API for Python sends both on every
  call (§4), so that refused the client outright.
- **Refused by name, with a sentence, when sent with a value**: `sourceCountry`, `countryCode`, `postalExt`,
  `interpolatePointAddress` (no ranges: the owner did not choose interpolation), `preferredLabelValues`, `searchWithin`, `start`, `num`, `matchID`, `matchIDFormat`,
  `returnMatchNarrative`, `comprehensiveZoneMatch`, `returnPrimaryMatchID`, `excludeIntersectionType`, and
  `featureTypes` other than `PointAddress`. Photon's service is unchanged.

### 5.7 The portal and Studio

- **`portals/self` `helperServices.geocode` lists locators beside Photon**, appended, each with the shape ADR-258 §5.8
  gives (`url`, the four extent fields, `name` the locator's title, `singleLineFieldName`, `suggest`, `placefinding`,
  `batch`). **The order is a server setting**, `GET`/`PUT /admin/settings/locators` — an ordered list of locator ids and
  `photon`. A locator joins the end of the list when it is made, and is listed only to a caller who may read it.
  INFERRED (§5.9 (6)). Each entry carries `zoomScale` 2000, a street's scale (§5.9 (11)). ~~**Studio has no screen for the
  order yet** — it is set through the API ([D-529](../architecture-debt.md)).~~ **Since 2026-12-09, Studio's
  Organization › Settings › Geocoding** (`locator-order.js`) lists the order with Move up, Move down, Remove and Add, and
  Photon in it when the server has one; the setting is the organization's (TenantRouting's organisation list), so it is
  there rather than in System › Utility services beside the server's geometry and routing services.
- **Studio** (`locator-studio.js`, *New item › Locator*) makes one from a layer — pick the layer, map its fields to the
  roles (guessed from Turkish and English field names), name it — and tries it: a search box that shows the candidates
  with their scores and kinds. The organisation's locators are listed above, each with *Try*. A locator starts private;
  ~~**nothing warns when it is shared more widely than its layer**, which would let a reader find the addresses of a layer
  they cannot open ([D-529](../architecture-debt.md)).~~ **Since 2026-12-09 its item page and its share dialog say so**:
  `GET /content/locators/{id}` gives whoever manages the locator its layer's sharing (`sourceSharing`, the groups named
  only to a reader who manages the layer too), and Studio names the readers who may use the locator and not open the
  layer — anybody not signed in, the other organizations, the organization, or a group — for the sharing saved and for
  the choice on screen in the dialog. **The server's answer is unchanged, and that is §3's decision, not an oversight:**
  a locator answers from its own index whoever may read the locator, as a view answers from its layer, and the owner
  confirmed this record as a whole on 2026-12-08. The night's brief asked that a locator never answer more than its
  layer's readers if this were found; it was found, and it is the decision §3 already records, so the warning is what
  was owed. Reversing it is the owner's to choose.

### 5.8 What is out, and v1-scope

- **Out: ~~street-range interpolation~~** (`StreetAddress`; the owner did not choose it), ~~**intersections**, a street
  centreline locator~~ *(in since 2026-12-29 by [ADR-380](ADR-380-a-locator-finds-numbers-along-streets.md))*, POIs, a multi-role or composite locator, and a country beyond the layer's own data.
- [v1-scope](../v1-scope.md) §3d's *geocoding* stays on its list as an engine for anything beyond this; **a point-address
  locator over a layer of this server is in**, by owner decision 2026-12-08. Q-84's recommendation — *the first: build the
  engine and require the customer to bring their own reference data* — is what this builds. The registers are the
  lead's to amend.

### 5.9 INFERRED items, listed for confirmation

1. The roles, and the ArcGIS fields they fill (§5.1).
2. Where a locator lives: an item, at `/rest/services/locators/{id}/GeocodeServer` (§5.1, §5.2).
3. Memory rather than the platform store for the index (§2 B, §5.3), the point ceiling 2 000 000, and the registered
   layer's 60-minute age limit.
4. The normalisation table (§5.4) — which words, and which become one token.
5. The score, the weights, the fuzzy distances and the tie order (§5.5).
6. The portal order as a setting, and a new locator joining its end (§5.7).
7. `reverseGeocode`'s default distance, 100 m, where the reference's tolerance for a single feature type is 500 m.
8. `forStorage` and `langCode` accepted with nothing to change; the batch ceiling 1000, and `SuggestedBatchSize`
   the smaller of that and 150.
9. A misspelt street-type word is still the type, and a street word matched to a locality counts 0.85 (§5.5).
10. A `StreetName` candidate answered beside the point it contains (§5.5).
11. `zoomScale` 2000 for a locator's portal entry (§5.7).
12. `reverseGeocode`'s `outFields` honoured for a locator as for `findAddressCandidates`.
13. The label's order: the number after the street (*Lale Sokak 12*), except when the street's last word is an English
    street type (*10 Fifth Avenue*) — `GeocodeServerWriter.NumberFirst`, which Photon's answers now follow too.
14. `matchOutOfRange` and `locationType` accepted with any value (§5.6).
15. *(Added 2026-12-10, D-525 — after the confirmation below, so not covered by it and open for confirmation.)* An idle
    index is let go after a day (`Graticula:Locators:IdleMinutes`, 1,440), looked for at most once a minute (§5.3).
16. *(Added 2026-12-10, D-525 repaid — after every confirmation below, so open for confirmation.)* A built index kept on
    the node's disk under StatePath by default (`Graticula:Locators:PersistIndexes`, true), its file holding the layer's
    addresses as the layer does; read back only while its stamp and a registered table's version hold; removed with its
    locator, with a day unasked, or once older than the idle limit with nothing holding it (§5.3).

**Confirmed by the owner 2026-12-08**, as a whole, in answer to a question that named an English street's number written before it, which changes Photon's labels too among the band's choices: *"Onaylıyorum"*. The items marked `INFERRED` above stand as decided; the marking is kept as the record of how each was reached.

**Confirmed by the owner 2026-12-09** (*"Hepsi yazıldığı gibi"*), the night's further INFERRED choices, made while
repaying D-528 and D-529: the portal's locator order is a screen under Organization › Settings › Geocoding; a locator
shared more widely than its layer keeps answering from its own index (§3), and Studio warns on the locator's page, in
its Share dialog and on the layer's own page instead of the server refusing; the warning names the layer's groups only
to someone who manages the layer, and says *other organizations* only on a multi-tenant server; making such a locator
public asks first.

**Confirmed by the owner 2026-12-10**, the `INFERRED` items added on the night of 2026-12-10: §5.9 item 15 — an idle index let go after a day. Asked as one question with the night's other readings: *"Hepsi yazıldığı gibi"*. The marking is kept as the record of how each was decided.

## Conditions

1. **Measured.** The index is built from ~1 000 000 generated address points, and its build time, its memory (managed
   heap after a full collection) and one request's latency at p50 and p95 are recorded in §4 from
   `benchmarks/locator-index/`. *(Discharged 2026-12-08: §4, 979,964 points, 58.9 MiB, p50 2.1–2.5 ms, p95 5.8–6.9 ms.)*
2. **Tested.** Unit tests for the normaliser (every Turkish `i` case, every abbreviation of §5.4, every house-number
   form), the score and reverse geocoding; conformance tests for each of the four operations and the refusals of §5.6,
   against a fixture locator. *(Discharged 2026-12-08: `AddressTextTests` and `AddressIndexTests` in
   Graticula.Core.Tests, 126; `LocatorServiceTests` in Graticula.Host.Tests, 32, every refusal of §5.6 among them;
   `ALocatorIsBuiltFromAPointLayerTests` in Graticula.Conformance.Tests — each operation, a refusal, privacy until
   shared and the portal entry — against the local fixture.)*
3. **Measured quality.** Precision and recall of the first candidate on a held-out set of misspelled queries generated
   from a fixture layer the queries were not written against, recorded in §4. *(Discharged 2026-12-08: §4, 99.4–99.7 %
   first candidate acceptable; precision 99.4 %, recall 99.0 % at score 80.)*
4. **A real client.** The Maps SDK for JavaScript — the `locator` module and a Search widget whose source is the
   locator — in a headless browser, and the ArcGIS API for Python's `geocode`, `batch_geocode` and `reverse_geocode`,
   against a fixture locator; recorded in §4. *(Discharged 2026-12-08: §4, both clients, every call named here.)*
5. **Studio.** The screen that makes and tries a locator passes the lead's ux-designer review.
   **DISCHARGED 2026-12-08** — the first review rejected the screens (a locator had no item page, focus was lost
   after a failed create, non-point layers were offered); the second confirmed the item page and the focus repairs and
   rejected three smaller faults (a false "no point layers" while the list loaded, red that never came off, one request
   per layer). Those were repaired — `/admin/layers` now names each layer's geometry type — and confirmed with the
   reviewer's own scripts at 1366, 768, 390 and 320 pixels.

## 6. Consequences

**Positive.** A customer with an address-point layer gets a locator ArcGIS clients find through the portal, with
type-ahead and batch, without a second process and air-gapped. Photon stays as it was.

**Negative.**
- Memory per locator per node, and a rebuild after every start and after a day unasked (§3, §5.3, D-525).
- ~~A registered layer's locator is up to an hour behind (§3, D-526).~~ A registered PostGIS table's locator is up to
  about ten seconds behind (§5.3, D-526 repaid 2026-12-10); a registered layer with no table version, up to an hour.
- Our score, not Esri's (§3).
- Pro's use of it — its Geocode Table and its default locator — is not driven here (nobody drives Pro's desktop UI in this
  work); owed.

**State.** The definition is an item, in the platform store. The index is a cache in each node, rebuilt from the layer,
never written anywhere.

**Ports created.** None new. `Graticula.Geocoding.IGeocoder` (ADR-258) gains its second implementation, and
`GeocodePlace` an optional engine score. Nothing is adopted: the normaliser, the index and the matcher are Tier 1.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | A million address points fit a node's memory as an index | Condition 1 |
| — | ArcGIS clients accept a locator at a path other than `Utilities/Geocode` and with no copyright | Condition 4 |

## 8. Dependencies

**Depends on:** [ADR-258](ADR-258-an-optional-photon-adapter-behind-geocodeserver.md) (the surface and the port),
[ADR-188](ADR-188-a-document-is-an-item.md) (documents as items), [ADR-280](ADR-280-3d-object-layers-hold-meshes.md) (a server-made item served
under a literal folder), migration 127 (a hosted layer's change stamps).

**Depended on by:** —

## 9. Revisit triggers

- Condition 1 measures more than 1 GB of managed heap for a million points: then §2 B (the store) is reconsidered.
- Condition 3 measures first-candidate precision below 0.9 on the misspelled set: then the score and the fuzzy
  distances are revisited.
- A customer asks for interpolation along street centrelines: that is a new owner decision, not an amendment.
- Pro refuses the locator or acts on its score in a way that makes §5.5 wrong.

## 10. Dissent

None recorded. The owner chose the point-address shape with Photon's measured weakness at house numbers in view.
