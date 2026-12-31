# ADR-312 — A hosted layer keeps and serves its contingent values, Studio writes them, and nothing refuses an edit for them

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — the resource's keys are the public reference's, but how a value is encoded in it is read off examples rather than stated, and no ArcGIS client has read a definition from this server yet (§11, conditions 5–7) |
| **Decided** | 2026-11-22, by owner decision for ArcGIS Enterprise 12.2 band 2, group 1: *"Sakla, sun, Studio'da yaz"* — the layer definition stores contingent values and field groups and serves them to clients, Studio authors them, they come in when Pro publishes, `applyEdits` does not reject a combination that is not valid, and Studio's own editor warns. Every point the public pages do not settle is marked `INFERRED` in §5 and listed in §5.9 |
| **Supersedes** | — (amends [ADR-235](ADR-235-grapy-holds-attribute-rules-contingent-values-and-replicas.md) §6: the server is no longer without them) |
| **Superseded by** | — (§5.4's encoding and options amended 2026-11-23 by [ADR-314](ADR-314-contingent-values-are-served-as-observed.md), from an observed ArcGIS answer) |

---

## 1. Context

A **field group** is a set of a layer's fields whose values depend on each other; a **contingent value** is one
combination of values those fields may hold together, for one subtype. ArcGIS Pro authors them; Field Maps, the Maps SDK
for JavaScript's Editor and Pro offer only the allowed combinations while somebody edits
([Pro: contingent values](https://doc.esri.com/en/arcgis-pro/latest/help/data/geodatabases/overview/contingent-values.html)).

The 12.2 comparison ([enterprise-12-2-gap.md](../research/enterprise-12-2-gap.md)) found them *missing on the server* and
present only in grapy ([ADR-235](ADR-235-grapy-holds-attribute-rules-contingent-values-and-replicas.md)), which keeps
them in the GeoPackage a tool works on. A layer published here therefore had no way to say *these two fields go together*,
and a field crew's form offered every combination of two drop-downs.

The public REST reference serves them in three places:

- the layer document's **`hasContingentValuesDefinition`** — true when the layer has them, otherwise false or absent;
- a layer resource, **`…/FeatureServer/{id}/contingentValues`**, new at 11.2, which returns the layer's whole definition
  with `idSubset` and `fieldGroupSubset` new at 12.2
  ([Contingent Values](https://developers.arcgis.com/rest/services-reference/enterprise/fs-contingent-values/));
- a service operation, **`…/FeatureServer/queryContingentValues`**, whose answer is the same shape for several layers
  ([Query Contingent Values](https://developers.arcgis.com/rest/services-reference/enterprise/query-contingent-values-feature-service/)).

And one door that writes them: a hosted layer's **`addToDefinition`** takes a `contingentValuesDefinition` with field
groups and contingent values and answers `addedContingentValueIds`, new at 12.2
([Add To Definition (Feature Layer)](https://developers.arcgis.com/rest/services-reference/enterprise/add-to-definition-feature-layer/)).

## 2. Alternatives considered

### Alternative A — keep them on the layer, serve them, enforce nothing on the server (chosen)

**Argument for.** It is what ArcGIS does. Pro's help says the restrictions *"are enforced in the application whenever a
value is placed in a field while editing"*, and the reference documents no server refusal. A server that refused would
reject edits Field Maps and Pro send without complaint against ArcGIS, and would make a non-restrictive group, which is
documented as *allowing* other values, mean something it does not.

**Argument against.** Data that does not satisfy the definition can be written by any client that ignores it, including
a script. The definition is advice that most clients follow.

### Alternative B — enforce them in `applyEdits`, as grapy's cursors do

**Argument for.** grapy already does (ADR-235 §5.6), and a rule that is checked is a rule the data keeps.

**Argument against.** It is not ArcGIS's behaviour and the owner refused it: *`applyEdits` does not reject*. grapy enforces
because arcpy's cursors do; a feature service does not. An existing dataset that was loaded before its groups were written
would also become uneditable row by row.

### Alternative C — keep them inside the field overrides, as subtypes are

**Argument for.** ADR-065 put a layer's subtypes on its subtype column's override, so no migration was needed, and a
contingent value is also a claim about columns.

**Argument against.** A subtype is a claim about one column; a field group spans several, and its contingent values carry
ids, a subtype each and a retired flag. Splitting one definition across several columns' overrides makes *which group owns
this value* a join, and makes renaming a group a write to every column in it. A column of its own costs one expand
migration.

### Alternative D — share grapy's storage

**Argument for.** One store, one implementation.

**Argument against.** grapy's store is the GeoPackage on the machine that runs the script (ADR-235 §5.1); the server's is
its catalogue. Neither can read the other's. What they can share is the **model**, and §5.1 makes them the same one.

## 3. Counterarguments to the preferred option

- **The encoding of a value is inferred.** The reference shows `types` and `values` arrays and five type codes, but does not
  say what a string code's value is, where a range's bounds go or whether `Any` takes a slot. A client that reads them
  differently will offer the wrong combinations, and nothing on this server will notice. §5.9 lists each reading and
  condition 5 waits for a real client.
- **An unenforced rule is easy to mistake for an enforced one.** Studio's Fields page says *enforced* about Values
  (ADR-065), and a reader may assume the same of contingent values. The page says the opposite in words (§5.6).
- ~~**Pro's publish does not carry them yet** (D-473). An owner who authors them in Pro and publishes will find them absent
  and has to write them again in Studio.~~ *(2026-12-11: it carries them — §5.8 — whole or not at all; a definition this
  server's rules refuse is named in the publish report and the owner writes it again in Studio.)*

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The layer flag is `hasContingentValuesDefinition`, true or false/absent | The service operation's page | [query-contingent-values-feature-service](https://developers.arcgis.com/rest/services-reference/enterprise/query-contingent-values-feature-service/) |
| The resource's top-level keys are `typeCodes`, `stringDicts`, `contingentValuesDefinition`; the operation's are the same with `contingentValuesDefinitions` | The two pages' response examples | [fs-contingent-values](https://developers.arcgis.com/rest/services-reference/enterprise/fs-contingent-values/), [query-contingent-values-feature-service](https://developers.arcgis.com/rest/services-reference/enterprise/query-contingent-values-feature-service/) |
| `contingentValuesDefinition` carries `layerID`, `layerName`, `geometryType`, `hasSubType`, `fieldGroups`; a group `name`, `restrictive`, `fields` (`name`, `id`, `fieldType`), `subTypes` (`code`, `name`, `domains`, `contingentValues`); a value `id`, `types`, `values` | The same examples | as above |
| `typeCodes` is `["Unknown","Any","Null","Code","Range"]`, and `types` holds indexes into it | The same examples | as above |
| `stringDicts` entries are `{"domain", "entries"}` | The same examples | as above |
| `idSubset`, `fieldGroupSubset` are 12.2 parameters of the resource; `f` takes `json`, `pjson`, `pbf` | The resource's page | [fs-contingent-values](https://developers.arcgis.com/rest/services-reference/enterprise/fs-contingent-values/) |
| The operation takes `layers`, `compactFormat`, `domainDictionaries`, `f` | The operation's page | [query-contingent-values-feature-service](https://developers.arcgis.com/rest/services-reference/enterprise/query-contingent-values-feature-service/) |
| `addToDefinition` takes `contingentValuesDefinition` with `fieldGroups` and `stringDicts`; added values carry no `id`; the answer carries `addedContingentValueIds` beside `success` | Examples five and six and the response syntax | [add-to-definition-feature-layer](https://developers.arcgis.com/rest/services-reference/enterprise/add-to-definition-feature-layer/) |
| Restrictive is the default; a retired value is not selectable; `<ANY>` accepts any value, `<NULL>` a null; contingent values apply to their subtype; enforcement is in the application while editing | Pro's help topic | [contingent-values (Pro)](https://doc.esri.com/en/arcgis-pro/latest/help/data/geodatabases/overview/contingent-values.html) |
| The reference pages' prose does not define a string code's value, a range's encoding, `Null`'s slot, retirement in REST, or a layer without subtypes | Read 2026-11-22; recorded as not read rather than guessed | the three pages above |
| Esri's JavaScript blog on contingent values could not be read (403) | Fetched 2026-11-22 | esri.com/arcgis-blog …/contingent-attribute-values-in-the-arcgis-api-for-javascript |

## 5. Decision

**A hosted layer keeps one contingent-values definition in its catalogue row, serves it where the reference serves it,
takes it from Studio and from ArcGIS's `addToDefinition`, and never refuses an edit because of it.** Studio's own editing
warns, and saves.

### 5.1 The model is grapy's

A definition is a list of **field groups** — a name, whether it is restrictive, and its fields in order — and a list of
**contingent values** — an id, the group it belongs to, a subtype code or none, whether it is retired, and one entry per
field of the group: `ANY`, `NULL`, `CODED_VALUE` with a code, or `RANGE` with a minimum and a maximum. These are grapy's
words and grapy's shape (`grapy_field_group`, and `grapy_contingent_value.entries` as `[field, type, value]`, ADR-235
§5.1), so a definition read out of one can be written into the other without translation. **The two stores stay apart**
(Alternative D): grapy's is a GeoPackage, the server's is `layer.contingent_values` (**INFERRED**: no public document says
where a server keeps them).

### 5.2 Storage

`layer.contingent_values jsonb`, null for none — migration 146, an **expand**: a node older than it never reads the
column, and serves the layer without the flag, which is what it served before. The catalogue's manifest carries every
layer column already (`to_jsonb`), so backup and restore carry this one. A **view** of a hosted layer (ADR-113) takes its
source's definition when it is created, as it takes its field overrides.

### 5.3 What a write must satisfy

Checked when Studio or `addToDefinition` writes, against the layer's columns as its table has them; a refusal names what
is wrong and nothing is stored:

- a group has a name, unique within the layer without regard to case, and at least one field — **INFERRED** at least two
  is not required, because Pro's tool page does not say so;
- each field is a column of the layer, not hidden, not the object id, the global id, the geometry or the subtype column
  (as ADR-235 §5.7's *no system or subtype fields*), and in at most one place in the group;
- each contingent value names a group that exists, gives an entry for every field of that group and no other, and a
  subtype code the layer has (or none on a layer without subtypes);
- `CODED_VALUE` is a code of the field's coded-value domain for that subtype when the field has one; `RANGE` is on a
  number or date field, with a minimum not above its maximum, and inside the field's range domain when it has one; `NULL`
  is on a field that allows nulls;
- ids are unique; a new value with no id takes one more than the highest held (as ADR-235 §5.8 h).

A field is **not required to have a domain** (**INFERRED**: Pro says fields *should* have domains, not must).

**Drift (ADR-063's answer).** A group that names a column the table no longer has, or one that has since been hidden, is
left out of what is served — inert rather than broken — and is shown on Studio's page so it can be removed. Nothing is
rewritten behind the owner's back.

### 5.4 What is served

- The layer document says **`hasContingentValuesDefinition: true`** when at least one group survives §5.3's drift rule,
  and says nothing otherwise (the reference allows absent for false; every other layer's document is written exactly as
  before).
- **`…/FeatureServer/{id}/contingentValues`** answers `typeCodes`, `stringDicts` and `contingentValuesDefinition` with the
  keys of §4, for `f=json` and `pjson` (and `html`, which this server answers as JSON as it does every resource). It takes
  `fieldGroupSubset` (names, comma separated, without regard to case) and `idSubset` (ids and ranges like `1-3`). A layer
  without a definition answers the same shape with no field groups (**INFERRED**: the page does not show one).
- **`…/FeatureServer/queryContingentValues`** answers `typeCodes`, `stringDicts` and `contingentValuesDefinitions`, one per
  layer named in `layers` that has a definition, or every such layer when `layers` is empty. `layers` takes ids, ranges and
  `-n` exclusions as the hosted page says.
- *Amended 2026-11-23 by [ADR-314](ADR-314-contingent-values-are-served-as-observed.md) §5.5, which observed a real ArcGIS
  server's answer: a range takes one slot, `{"range":[min,max]}`; a field's `id` is its position in the group; a layer
  without subtypes puts `domains` and `contingentValues` on the group; a retired value is served with `"retired": 1`;
  dictionaries hold the codes used, in first-use order. `f=pbf`, `compactFormat=false` and `domainDictionaries` are
  answered (D-474 repaid), and the documents say `"JSON, PBF"`. The paragraphs below are left as they were decided.*
- **Encoding (each INFERRED from the examples, §5.9):** a field's `id` is its position in the layer document's `fields`;
  `domains` maps each group field that has a domain for that subtype to the domain's name; a `CODED_VALUE` on a number is
  the number; a `CODED_VALUE` on text is the **index of the code in that domain's `stringDicts` entries**, whose `entries`
  are the domain's codes in its order — and a text field with no coded domain gets a dictionary named for the field;
  `RANGE` takes **two slots**, minimum then maximum; `ANY` and `NULL` take **no slot**. A layer without subtypes says
  `hasSubType: false` and puts its values under **one `subTypes` entry with code 0 and an empty name**. A **retired value
  is not served** — REST has no key for retirement and a retired value is one a client must not offer.
- `f=pbf`, `compactFormat=false` and `domainDictionaries` other than `none` are **refused by name** with a 400 (D-474),
  rather than answered as JSON that a protobuf or a decoded reader would misread.
- **The FeatureServer document says `supportedContingentValuesFormats: "JSON"`** when one of its layers or tables serves a
  definition, and says nothing otherwise (*added 2026-11-23*). The reference's *Query Contingent Values* page names this
  service-level property with the example `"JSON, PBF"`
  ([Query Contingent Values](https://developers.arcgis.com/rest/services-reference/enterprise/query-contingent-values-feature-service/)).
  Without it, ArcGIS Field Maps on a device asked `FeatureServer/0/contingentValues?f=pbf`, was refused (D-474), and offered
  every value; saying the one format answered is what the property is for. Protobuf is still not answered: no public schema.

### 5.5 What writes it

- **Studio** (§5.6), through `GET` and `PUT /admin/layers/{name}/contingent-values` — the whole definition in, the stored
  one out; the privilege and ownership checks of `/admin/layers/{name}/fields`. **Hosted layers only** (**INFERRED**, from
  the reference's *layer-level editing through the admin API is only supported for hosted feature services*); a registered
  layer is refused by name.
- **ArcGIS's `addToDefinition`** on a hosted layer, with a `contingentValuesDefinition`: field groups (`name`,
  `restrictive` defaulting to true, fields as `{"name"}` objects — **INFERRED**: example five's fields are read from the
  group's `fields` or from a `fields` inside its `contingentValues`, since the summary of the page puts them there) and
  contingent values under `subTypes` in the resource's own encoding, decoded with the request's `stringDicts`. Groups
  that already exist are refused by name rather than replaced; values are appended with new ids, which the answer
  returns as `addedContingentValueIds`. A document with both `fields` and `contingentValuesDefinition` is refused, and the
  caller sends them one at a time (the existing door applies fields; adding columns and naming them in a group in one
  call would order two writes this server makes in two transactions).
- ~~**`deleteFromDefinition` and `updateDefinition` of contingent values** are not served (D-475): the reference pages for
  them do not mention contingent values, and Studio replaces the whole definition.~~ *Amended 2026-12-10 (D-475 repaid):*
  **ArcGIS's `deleteFromDefinition` and a layer's `updateDefinition` take a `contingentValuesDefinition` too**, in the
  resource's own shape, so that what a client read from `contingentValues` is what it can send back. The reference pages
  for both still say nothing of contingent values (read 2026-12-10, Enterprise and Online), so **every point below is
  INFERRED** (§5.9, items 15–20):
  - **`deleteFromDefinition`**: each `fieldGroups` entry names a group. One that lists contingent values — by `id`, under
    `subTypes[].contingentValues` or in its own `contingentValues`, objects or bare numbers — deletes those values; one
    that lists none deletes the group **and its values**, as Pro's *Delete Field Group* says deleting a group does. A group
    or a value the layer does not have, or a value named under a group it does not belong to, is refused by name and
    nothing is applied. The answer is `success` with **`deletedContingentValueIds`**, every id that went.
  - **`updateDefinition`** (a layer's — the first layer-level `updateDefinition` here): a group named in `fieldGroups`
    changes its `restrictive` and its `fields` where they are given (fields replace, as Pro's *Alter Field Group* says
    they do); a value named by `id` changes its `types` and `values` (decoded with the request's `stringDicts`, as
    `addToDefinition`'s are), its `retired` (`true`/`false`/`1`/`0`; absent keeps it, because the compact answer says
    nothing of a live value) and, under `subTypes`, its subtype. Nothing is added — a group or a value the layer does
    not have is refused, and `addToDefinition` adds — and the changed values, with every value of a group whose fields
    changed, are judged again by §5.3. A group whose fields change must have its values given anew in the same request.
  - Every other key of a layer's `updateDefinition` is **refused by name** (a layer's fields, domains, subtypes and
    drawing are changed on its Studio pages); before this a layer's `updateDefinition` answered 404.
    *Amended: `orientedImageryInfo` is taken since [ADR-374](ADR-374-a-point-layer-may-hold-oriented-imagery.md), and
    `drawingInfo` since [ADR-377](ADR-377-a-layer-s-drawing-is-changed-through-updatedefinition.md) (2026-12-29); each is sent alone.*
  - ~~None of the three doors raises a webhook event (D-599).~~ *Amended 2026-12-11 (D-599 repaid):* **every door that
    changes a layer's contingent values — these three and Studio's `PUT /admin/layers/{name}/contingent-values` — raises
    the feature service's `LayerDefinitionChanged` for that layer**, after the change is stored, with
    `keys: ["contingentValuesDefinition"]` in the payload as `FeatureServiceDefinitionChanged` names the keys of a
    service's change (ADR-266 §5.2). A webhook may now name `LayerDefinitionChanged`; until today it was refused as a
    type this server never raised. **INFERRED** (§5.9 item 23): that a contingent-values change is a layer-definition
    change, and that the layer's other definition changes need not raise it yet (D-614).
- ~~**Pro's publish** does not carry them (D-473, §5.8).~~ *(2026-12-11: it does — §5.8.)*

### 5.6 Studio

**Authoring** is a section of the hosted layer's **Data › Fields** view, under the Fields table, in its own script
(`contingent-studio.js`): the field groups (name, restrictive, fields from the layer's columns), and for the open group a
table of its contingent values with a control per field — *Any*, *Null*, a code from the field's domain or a typed value,
or a range — a subtype where the layer has subtypes, *retired*, and delete. One **Save** writes the whole definition and
the server's refusal is said in a polite live region. A re-render puts focus back on the control that caused it.

The page says, in words: *contingent values guide editors in Field Maps, Pro and Studio; the server does not refuse an
edit that breaks them.*

**Editing narrows the lists, and warns.** The Map Viewer's attribute form and its attribute table read the layer's
`contingentValues` resource when its document says `hasContingentValuesDefinition`, and check every restrictive group of
the feature being saved. A combination no value allows is **said in an `aria-live` region as it is typed and again when
saved, and the save goes through**.

*Amended 2026-11-23 by owner decision, answered in a question dialog after the design review of 2026-11-22 rejected the
screens:* ***"Listeyi daralt, yine uyar"*** *— narrow the list, and still warn.* Each coded-value drop-down in the form
and in the table's cells (which are drop-downs for a coded field) is **narrowed to the values the restrictive field groups
allow, given the other fields' current values**, the way ArcGIS Pro's Attribute pane narrows it. A field the other fields
leave empty is not narrowed by them, so an empty form offers the values some combination lists. Then:

- a value **typed or already stored** that is not allowed is **still warned about and still saved** — the drop-down keeps
  the value the control holds and the value the feature held, so narrowing never changes a value the editor did not
  choose. Only the feature's own value is labelled, and about itself: *(saved value)*; why it is not allowed is the
  warning's to say. In the table's cells no option carries a label — the cell's mark does (design re-review N2);
- **the server still does not refuse** (§5.7);
- **retired values are not offered for a new edit**, and an existing feature's retired value stays selectable, labelled
  *(retired)*, and is **not warned about** while the feature still holds it. Only the value that is itself retired is
  labelled: beside a retired Boeing 707, *707* says *(retired)* and *Boeing*, which other combinations list, says
  nothing (third review R1). Since [ADR-314](ADR-314-contingent-values-are-served-as-observed.md) §5.5 the resource
  serves a retired value with `retired: 1`, so every reader's Map Viewer knows what is retired; a signed-in reader who
  may read the layer's stored definition (`GET /admin/layers/{name}/contingent-values`) reads that, which says the same.
  A definition that cannot say what is retired — one read from a server that serves no `retired` key — is still met
  quietly: a combination the feature holds and has not changed is said in one line that is not live — *"This feature
  holds a combination the layer does not offer for new edits."* — its value is labelled *(saved value)*, and a change
  is warned about as before (re-review N1, third review R7).
- **INFERRED:** a group whose other fields already hold a combination no value lists does not narrow the field — the
  warning says the combination is not listed, and a list narrowed to nothing would leave no way out but the other field.

**A typed number is read by one rule on every Studio screen** (`wwwroot/number-text.js`, `ntParseNumber`, which
webmap.js, form-info.js and contingent.js call; tests in `tests/js/number-text.test.js`): one comma or one point is the
decimal separator, so `90,5` is ninety and a half — the Map Viewer's `<input type=number>` once read it as 905 and the
check then judged a size ten times too large (re-review N4); nothing groups thousands; and `1,500` or `1.500` is refused
with a sentence, because either could mean fifteen hundred. The separator is not read from the browser's locale. A
field whose text is not a number is no value to the check: its own sentence says what is wrong, as it is typed (third
review R4).

The warning names fields by alias and codes by their names, says what the first field's value allows (*"Boeing allows
Model 737 or 747. You can still save."*), never names the field group, and says a retired combination is retired. Its
live part changes only when the set of broken groups changes; what is allowed is said beside it, not live, and the
controls of a broken group are described by it. In the table, the cells of such a row are marked and the save's status
names the rows as the table shows them. The check follows grapy's rule (ADR-235 §5.8 h): a restrictive group with no values for the feature's subtype
does not restrict, a feature whose group fields are all null is not restricted, and a retired value — which the resource
does not carry — is therefore warned about. The check is one pure function (`contingent.js`) that the editor and Node's
test runner both load, and the Map Viewer's glue is its own file (`contingent-editor.js`).

### 5.7 `applyEdits`

**Unchanged.** It does not read the definition. A combination no value allows is written, as ArcGIS writes it.

### 5.8 What does not carry them yet

- ~~**The offline replica** (ADR-288). The mobile geodatabase's `GDB_Items` has a `ContingentValues` column, a blob, and
  [mobile-geodatabase-format.md](../research/mobile-geodatabase-format.md) records nothing of its encoding. Writing bytes
  Field Maps would read as a definition needs that encoding, and none is public. **Not written** (D-472).~~
  *Amended 2026-12-10 (D-472 repaid):* **the offline replica carries the definition the layer serves.** Still not
  public; **observed** ([mobile-geodatabase-format.md](../research/mobile-geodatabase-format.md) §7): in a sample mobile
  geodatabase Esri publishes and in files ArcGIS Pro 3.7 wrote, a dataset's field groups are `<FieldGroups>` in its
  item's definition XML and its values are the protobuf answer's `Definition` message in `GDB_Items.ContingentValues`,
  with the file's own range encoding (dates in OLE days; whole 32-bit bounds as zigzag varints, anything else as doubles)
  and three codes the REST answer was never seen with (Single, Double, BigInteger). The served definition is written —
  drift left out, retired values kept and marked. ArcGIS Pro's `arcpy.da.ListContingentValues` read a file this server
  wrote with every value as written. ~~**A layer with subtypes is written without them** (D-600): the file gives its
  dataset no subtypes for the values to name.~~ *Amended 2026-12-11 (D-600 repaid):* **a layer with subtypes is written
  with them, and with its values.** The dataset's definition names them as ArcGIS Pro 3.7 writes them through `arcpy`
  (research note §7): `<SubtypeFieldName>`, `<DefaultSubtypeCode>` and `<Subtypes>` between `ExtensionProperties` and
  `ControllerMemberships`, each subtype with a `SubtypeFieldInfo` for every field it gives a domain (its own, or the
  field's when inherited) or a default — typed `xs:short`, `xs:int`, `xs:long`, `xs:float`, `xs:double`, `xs:string` or
  `xs:dateTime` by the field's type — and a subtype's own domain is an item of the file related to the dataset as the
  field's are. Each value keeps its subtype code in the blob (member 2), as Pro wrote it. `arcpy.da.ListSubtypes` and
  `arcpy.da.ListContingentValues` read this server's file with every subtype, default, domain and value as written. A
  definition naming subtypes whose layer document carries none is still left out of the file. **INFERRED:** the rule between the two range encodings (§7, eleven
  observations), and leaving the dataset's `RequiredGeodatabaseClientVersion` at 10.2 where Pro's files say 12.3 or
  13.2 — Pro reads it; Field Maps was not driven.
- ~~**Pro's publish** (ADR-191). The file geodatabase inside a service definition keeps contingent values in a form neither
  Esri's published XML workspace schema (which predates them) nor GDAL's OpenFileGDB driver reads. **Not read** (D-473).~~
  *Amended 2026-12-11 (D-473 repaid):* **a geodatabase import — Pro's publish (ADR-191) and Studio's upload alike —
  carries the archive's field groups and contingent values.** The premise was wrong: a file geodatabase ArcGIS Pro 3.7
  wrote keeps them exactly as a mobile one does (research note §7) — `<FieldGroups>` in the table's item definition and
  the same message in `GDB_Items.ContingentValues` — and GDAL's OpenFileGDB driver hands that column over as binary
  (measured with GDAL 3.12 and 3.13). The reader passes both on with the archive's field names; the importer maps them
  to the columns it made, decodes the message with every member §7 observed (dates from OLE days, text through the
  string table, the REST answer's Double range too), and judges the whole definition by §5.3 against the columns,
  domains and subtypes the import stored. **All or nothing:** a definition that does not fit — a member the reader does
  not know, a group naming a column the import did not make, ~~`NULL` offered on a column the import made `not null`
  (D-601)~~ — is left off whole and named in the report's `notCarried`, and the layer is published either way; the
  report's `contingentValues` counts what came. **INFERRED:** all or nothing rather than the values that fit (storing
  some would allow combinations the archive's owner ruled out); refusing an unknown member rather than reading it as
  `Any`; and the report key. *Amended 2026-12-11 (D-601 repaid):* `NULL` on a column every row filled is no longer a
  refusal, and that premise was half wrong. The table an import makes has **no** `not null` column
  (`PostGisImporter.CreateTable` writes none, and the served layer says `nullable: true`); only the description the
  import judged the definition against said `not null` of a column no row left empty. That description now says what
  the table is — nullable — so a value offering `NULL` there is judged as the served layer would judge it. **INFERRED**
  (§5.9 item 24): describing the made columns as the table is, rather than tightening the table or trimming the value.
  A layer with subtypes is carried (the hosted layer has them; ~~unlike the replica of D-600~~ the replica does too since
  2026-12-11):
  a value Pro wrote without a subtype code is subtype 0, as proto3 leaves a 0 unwritten — **INFERRED**, not observed
  in a Pro file with subtypes. Pro's *Overwrite Web Layer* replaces rows only (ADR-191 §5.6) and leaves the layer's stored
  definition as it is, as it leaves its domains.

### 5.9 INFERRED, for confirmation

*2026-11-23: items 3, 5, 6 and 7 were **refuted** and items 2 and 4 **confirmed** by observation — [ADR-314](ADR-314-contingent-values-are-served-as-observed.md) §5.5 and [contingent-values-pbf.md](../research/contingent-values-pbf.md) §5.*

1. Storage in a layer column of the server's own, in grapy's model (§5.1, §5.2).
2. A text code's value is its index in the domain's `stringDicts` entries, and the entries are the domain's codes (§5.4).
3. A range takes two slots, minimum then maximum (§5.4).
4. `ANY` and `NULL` take no slot (§5.4; `ANY` is shown by example five's `[3,1]` with one value, `NULL` by analogy).
5. A field's `id` is its position in the layer's `fields` (§5.4).
6. A layer without subtypes serves one `subTypes` entry with code 0 and an empty name (§5.4).
7. Retired values are kept and not served (§5.4).
8. A layer without a definition answers the resource with no field groups (§5.4).
9. Writes on hosted layers only (§5.5).
10. Example five's group fields are read from the group or from its `contingentValues` (§5.5).
11. A field need not have a domain, and a group may have one field (§5.3).
12. Studio's warning follows grapy's unrestricted cases (§5.6).
13. A group whose other fields hold a combination no value lists does not narrow a field's list (§5.6, 2026-11-23).
14. A field another field leaves empty is not narrowed by that field (§5.6, 2026-11-23): an empty field has chosen
    nothing to narrow by. Not read from Esri's documentation; Pro's behaviour was not measured here.
15. `deleteFromDefinition` and a layer's `updateDefinition` take `contingentValuesDefinition` in the resource's shape
    (§5.5, 2026-12-10). Neither reference page mentions contingent values.
16. A `deleteFromDefinition` group entry that lists no values deletes the group with its values; one that lists values
    by `id` deletes only those (§5.5).
17. `deleteFromDefinition` answers `deletedContingentValueIds` beside `success`, as `addToDefinition` answers
    `addedContingentValueIds` (§5.5).
18. `updateDefinition` changes in place and never adds; a missing group or value is a refusal, not an add (§5.5).
19. An absent `retired` keeps a value's retirement; `0` or `false` un-retires it (§5.5).
20. A layer's `updateDefinition` refuses every key but `contingentValuesDefinition` rather than ignoring it (§5.5).
21. A geodatabase import carries the archive's definition whole or not at all, and refuses a member it does not know
    (§5.8, D-473).
22. On a layer with subtypes, a value the file gives no subtype code is subtype 0 (§5.8, D-473).
23. A change to a layer's contingent values, from any door, is the feature service's `LayerDefinitionChanged` for that
    layer, with `keys: ["contingentValuesDefinition"]`; the layer's other definition changes (title, visible range,
    time field, drawing, a view's definition) do not raise it yet (§5.5, D-599, D-614, 2026-12-11). ArcGIS's
    reference lists the change type without saying which changes raise it.
24. A geodatabase import judges an archive's contingent values against the columns as the table it made has them —
    nullable — and not against "no row left it empty"; the table is not tightened and no value is trimmed (§5.8, D-601,
    2026-12-11).

## 6. Consequences

**Positive.** A layer published here can tell Field Maps, Pro and the Maps SDK which combinations go together, through the
addresses those clients read; an owner writes them in Studio or with the ArcGIS API for Python's `add_to_definition`; and
the model is the one grapy already speaks.

**Negative.** Seven encoding readings rest on examples (§5.9). ~~The offline replica and Pro's publish do not carry them
(D-472, D-473).~~ *(2026-12-10/11: both carry them, the replica without a layer's subtypes (D-600) and the import whole
or not at all (D-601) — §5.8. 2026-12-11: the replica carries a layer's subtypes too, and the import no longer refuses
a value offering `NULL` on a column every row filled — D-600, D-601 repaid.)* A protobuf reader is refused (D-474). ~~A definition can only grow through ArcGIS's door and be replaced
whole through Studio's (D-475).~~ *(2026-12-10: ArcGIS's doors now also change and shrink one, in a shape inferred from the
resource's — §5.5.)* Data that breaks the definition is written by any client that ignores it — by decision.

**State.** One nullable `jsonb` column on `layer` (migration 146), shared by every node because it is the catalogue; it
travels in backups with the rest of the row. Nothing is held at runtime beyond the catalogue reads every layer already
makes. The Map Viewer keeps a layer's fetched definition for the life of the page.

**Ports created.** None; no dependency is adopted.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | ArcGIS clients read contingent values from `contingentValues` or `queryContingentValues` and enforce them in the form, as Pro's help says Pro does | Unverified against Field Maps or the JS SDK on this server (condition 5) |

## 8. Dependencies

**Depends on:** [ADR-063](ADR-063-a-field-list-may-differ-from-the-table.md) (drift), [ADR-065](ADR-065-domains-and-subtypes.md)
(domains and subtypes), [ADR-113](ADR-113-a-hosted-layer-has-views.md) (views), [ADR-235](ADR-235-grapy-holds-attribute-rules-contingent-values-and-replicas.md)
(the model), [ADR-288](ADR-288-offline-sync-is-in.md) (the replica that does not carry them yet),
[ADR-191](ADR-191-arcgis-pro-publishes-hosted-feature-layers.md) (the publish that does not carry them yet).

**Depended on by:** none yet. The forms work of the same band (ADR-313) writes `formInfo`, which is separate.

## 9. Revisit triggers

- Field Maps, the JS SDK or Pro is pointed at a layer here with a definition and offers combinations the definition does
  not allow, or refuses ones it does: §5.4's encoding is then measured against what the client expects.
- Esri publishes the encoding of a text code, a range, `NULL`, or the mobile geodatabase's `ContingentValues` blob: §5.9
  and D-472 are revised.
- A client asks for `f=pbf` (D-474) or sends `deleteFromDefinition` with contingent values (D-475) — *since 2026-12-10
  answered in an inferred shape (§5.5); a client that sends another shape, or Esri documenting one, revises items 15–20
  of §5.9.* *Field Maps asked
  for `f=pbf` on 2026-11-23; the service document now says JSON (§5.4), and D-474 records it.*
- The owner wants the server to refuse an invalid combination: Alternative B is reopened.

## 10. Dissent

None recorded. Alternative B is the owner's refusal, not a disagreement.

## 11. Conditions

1. **The layer flag and the `contingentValues` resource are served in §5.4's shape**, with `fieldGroupSubset` and
   `idSubset`, and `queryContingentValues` with `layers`, checked by conformance tests against a running server.
   **DISCHARGED 2026-11-22**: `ContingentValuesTests.A_definition_is_kept_served_filtered_and_never_refuses_an_edit` and
   `…A_layer_with_subtypes_serves_its_values_under_each_subtype` (tests/Graticula.Conformance.Tests) against the local
   fixture, and the encoding by `ContingentValuesAreKeptAsGrapyKeepsThemTests` (tests/Graticula.Host.Tests).
2. **`applyEdits` accepts a combination no contingent value allows**, checked by a conformance test that writes one and
   reads it back. **DISCHARGED 2026-11-22**: the same conformance test adds `model = 999` against a restrictive group
   through `applyEdits`, is answered `success`, and queries it back.
3. **Studio's `PUT /admin/layers/{name}/contingent-values` stores what §5.3 allows and refuses the rest by name**, and a
   registered layer is refused, checked by tests. **DISCHARGED 2026-11-22**: the conformance tests store, refuse an
   unknown field, a code outside the domain, `NULL` on a non-null field, the subtype column and a value with no subtype
   on a subtyped layer, each by name; `ContingentValuesAreKeptAsGrapyKeepsThemTests` covers the rest of §5.3 and
   `Only_a_hosted_layer_that_is_not_a_view_is_written` the registered and view refusals.
4. **`addToDefinition` with a `contingentValuesDefinition` adds groups and values and answers
   `addedContingentValueIds`**, checked by a test against a running server. **DISCHARGED 2026-11-22**: the conformance
   test adds a group in example five's shape and a value in example six's (a text code through `stringDicts`), reads
   `addedContingentValueIds` `[5]`, finds both in the resource, and is refused a group that already exists.
5. **A real ArcGIS client reads a definition from this server and offers only the allowed combinations** — Field Maps on a
   device, or the Maps SDK for JavaScript's Editor. ~~Open: needs a device or a browser session with the SDK, which this
   work did not drive.~~ **DISCHARGED 2026-11-23**, on dev.graticula.com (branch b2-merge, c4097f77) with Field Maps 26.2.2 on the Android emulator, once ADR-314 served the protobuf Field Maps asks for, on a hosted layer whose `make` (Boeing, Airbus) and `model` (A320, B737, B747) carry coded domains and one restrictive group allowing Airbus–A320, Boeing–B737 and Boeing–B747: Field Maps asked `contingentValues?f=pbf` and `fieldGroups?f=json`, both answered 200; with *Make* Boeing the *Model* list put B737 and B747 under *Recommended* and the rest under *Other*; with Airbus it recommended A320 alone and selected it; and Boeing with no model was marked *Value combination is invalid* on both fields. Before ADR-314 the same device asked pbf twice, got 400 and offered all three models flat (2026-11-22).
6. **Studio's attribute form and table warn in an `aria-live` region and still save**, with the check tested headless in
   Node and the screens reviewed. **PARTLY DISCHARGED 2026-11-22**: `node --test tests/js/contingent.test.js` (8 pass)
   checks the decoding and the check; the attribute form was driven in headless Chrome on the fixture — typing
   `model = 999` said the combination in `#editCv` (`aria-live="polite"`), Save went through, and the status line said
   *Saved anyway*; in the attribute table, `model = 12345` saved and `#tableStatus` (`aria-live="polite"`) said
   *1 row saved. Saved anyway — …* naming the row. Open: neither screen, nor Studio's authoring section, has had its
   design review. *2026-11-23:* the design review of 2026-11-22 **rejected** the three screens (twelve findings); each
   was repaired on branch `b2-fix-cv` and the lists now narrow (§5.6, owner decision 2026-11-23). *2026-11-23, later:*
   the **second design review ran** on the rebuilt fixture and verdicted **accept with fixes** — eleven of the twelve
   findings fixed, one partly — and listed twelve more (N1–N12: chiefly a held retired combination warned about as the
   form opened, kept options all labelled *not listed*, `1,500` read as 1.5, and the Map Viewer's `<input type=number>`
   reading `90,5` as 905). Each was repaired on `b2-fix-cv` and driven in headless Chrome at 1440, 768 and 390;
   `node --test tests/js/contingent.test.js` 28 pass. The **third render** verdicted **accept with fixes**, not to be
   merged before R1 (a live make labelled *(retired)* beside a retired pair); R1–R8 were repaired on `b2-fix-cv` after
   it was brought up to b2-merge (ADR-314 in), and driven at 1440, 768 and 390. Still open until the lead confirms
   R1–R8. A **fourth render** found two more (M1: a three-decimal number refused with advice that repeated it;
   M2: the narrowing hint covering the next field) and three minors; all were repaired. **DISCHARGED 2026-11-23** on the
   **fifth render**, verdict *ship*: every earlier finding confirmed fixed at 1440, 768 and 390 in both themes, a real
   click at the next field's top edge lands at every width, every decimal form the screen suggests is accepted, axe and
   the state, target and overflow gates clean on the reviewed sections; its two layout and wording minors (P1, P3) were
   repaired by the lead the same day, and P2 (the table keeps a superseded reason until blur) and P4 are left as minors.
7. **The offline replica carries the definition** (D-472). ~~Open: the blob's encoding is not public.~~
   **PARTLY DISCHARGED 2026-12-10** (branch e-cv): `createReplica`'s mobile geodatabase carries the served field groups
   in the dataset's definition and the values in `GDB_Items.ContingentValues`, in the encoding observed in Esri's sample
   file and in files ArcGIS Pro 3.7 wrote (§5.8; research note §7). `ContingentValuesOfflineTests` (conformance, local
   fixture) downloads a replica and reads both; `ContingentValuesInTheFileTests` (Offline.Sqlite.Tests) checks each entry
   member against Pro's; `arcpy.da.ListContingentValues` read the writer's file back with every value as written
   (by hand, 2026-12-10). Open: ~~a layer with subtypes (D-600), and~~ Field Maps on a device reading it offline.
   *2026-12-11 (branch f-cv, D-600 repaid):* a layer with subtypes is carried with them —
   `ContingentValuesOfflineTests.A_replica_of_a_layer_with_subtypes_carries_them_and_its_values` (conformance, local
   fixture) and `ContingentValuesInTheFileTests.A_layer_with_subtypes_carries_them_and_its_values_name_them`
   (Offline.Sqlite.Tests); `arcpy.da.ListSubtypes` and `arcpy.da.ListContingentValues` (Pro 3.7) read the writer's file
   with both subtypes, their defaults and domains, and all seven values under the subtypes they name (by hand).
   **DISCHARGED 2026-12-31**, Field Maps 26.3.2 on the emulator against dev, in airplane mode on an area it had
   downloaded. After *Boeing* in Make, Model's list recommends B737 and B747 and puts the rest under *Other*, as it does
   online. It took two corrections. The dataset said client version 10.2, at which Field Maps leaves the field groups
   unread and offers every model; a dataset that carries field groups says 12.3 now. And an area with no row in it could
   neither be opened nor added to (ADR-288 condition 5's notes). With both, an area taken of an empty layer was opened with
   the network off, a point placed, both lists answered and the feature sent; *Sync now* then brought `BOE`/`B747` to the
   layer.
8. **Pro's publish carries the definition** (D-473). ~~Open: the file geodatabase's storage is not public.~~
   **PARTLY DISCHARGED 2026-12-11** (branch e-cv): the storage is not public but is observed, and is the mobile geodatabase's
   (§5.8; research note §7). The geodatabase reader passes a table's field groups and `ContingentValues` blob to the
   importer, which stores them when §5.3 accepts the whole definition and names them in `notCarried` when it does not.
   `GeodatabaseReadsCorrectlyTests` (conformance, local fixture) imports a geodatabase whose `places` carries two groups
   and five values — members 1, 2, 3, 5, 7, 8 and 10 and Any, a retired value, a date range and code — and reads each back from
   the layer's `contingentValues`; `arcpy.da.ListContingentValues` read the same fixture with every value as written
   (by hand, 2026-12-11), so the fixture is in the form Pro reads. `ContingentValuesInTheFileTests` (Offline.Sqlite.Tests)
   reads the writer's file encoding back value for value and refuses malformed bytes. Open: a service definition ArcGIS Pro
   staged was not opened to see that its geodatabase keeps the column (Pro's desktop is not driven; the import path is
   the one a staged geodatabase takes, ADR-191), and a Pro-written file with subtypes and contingent values was not read.
   **DISCHARGED 2026-12-31.** ArcGIS Pro 3.7 staged a service definition from a file geodatabase it made — a layer with two
   subtypes, two field groups and four contingent values: a code, Any, a range of 3 to 12, and a retired one — and published
   it to the development deployment. The service answered the subtypes, both groups and all four values, each under its
   subtype and the retired one marked, from `contingentValues`: the staged geodatabase keeps the column, and a Pro-written
   file with subtypes was read. The same publish showed a whole-valued Double field arriving as an Integer, which a hosted
   layer now declares from the geodatabase's own field types (ADR-390).
