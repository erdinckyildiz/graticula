# ADR-386 — Studio runs and builds sites

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on reading the items (measured on public ones) · `MEDIUM` on what Studio writes, which no ArcGIS application has opened · `MEDIUM` on §5.9 |
| **Decided** | 2026-12-29, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.9 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

ArcGIS Enterprise Sites gives an organisation a web site over its content: pages an author lays out, a search over the items of some groups, a page for each item with a map, a table and downloads. ArcGIS Hub is the same on
arcgis.com, with more. Graticula had the items and the groups and nothing to show them to a citizen with: its content list is Studio's own, for members.

## 2. Alternatives considered

### Alternative A — an experience does it

**For.** Studio has a page builder ([ADR-361](ADR-361-studio-runs-and-builds-web-experiences.md)). **Against.** An experience has no catalog, no page for an item, no address of its own and no feed; and a site made in ArcGIS would not open.

### Alternative B — a separate content management system

**For.** They are good at words. **Against.** Another product and database beside this one (CLAUDE.md §6), and it knows nothing of who may read an item.

### Alternative C (chosen) — ArcGIS's site items, read from data, drawn and written by Studio

## 3. Counterarguments to the preferred option

- **The format is not published.** It was derived as the other three were ([site-format.md](../research/site-format.md)). A card Studio does not know is kept as it came and named to the author.
- **A fourth page builder.** It is the story builder's bar, panel and dialogs over another document. What the two copied from one another is [D-658](../architecture-debt.md).
- **A public address invites strangers.** A site shows a reader what that reader may already read, and nothing else. Nothing on it is read with the author's rights.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The document's shape, and that one reader serves both products' items | 416 public sites and pages; 408 have a layout and are read without an error, 8 have none | [site-format.md](../research/site-format.md); 2026-12-29 |
| What a data portal asks of a dataset | Project Open Data metadata schema 1.1; DCAT-AP 2; RSS 2.0 | resources.data.gov, the European Commission's SEMIC, rssboard.org |
| The reader, the builder, downloads and the feeds work | walked in Chrome on a local server as an owner and as a visitor, at 1440, 390 and 320 px, in English, Turkish and Arabic | measured 2026-12-29 |

**Not read:** the draft file's name was not in any public item; `draft-<time>.json` is general knowledge of the products and is marked so in site-format.md.

## 5. Decision

### 5.1 The items are ArcGIS's

A site is a `Site Application` and a page a `Site Page`, as Enterprise writes them; Hub's `Hub Site Application` and `Hub Page` are read and changed too. What Studio does not understand it keeps.

### 5.2 The page

`/studio/site.html?id=` or `?site={name}` draws a site: its header, sections and footer, its search, its pages and a page for each item of its catalog. All are places in one page (`#/search?q=…`,
`#/pages/{address}`, `#/content/{item}`), and the address of each can be sent and opened. Words are cleaned as every word a member wrote is ([ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md) §5.3); the classes of
Bootstrap 3 that authors use for buttons and columns are drawn. Colours that cannot be read on their ground are moved until they can.

### 5.3 The catalog

The items of the site's groups, up to the thousand that changed last. The search, its tabs and its counts work over what the **reader** may read. The site is not an item of itself.

### 5.4 An item's page

A map, the records in a table, the fields, the item's own words and licence, and downloads. A layer's **CSV and GeoJSON are written by the page** from the service, as the reader, up to 200,000 records. GeoPackage, Shapefile, Excel, file
geodatabase and KML are the server's own export, for a member with the right to it. A file is given as it is.

### 5.5 Addresses

`/sites/{name}` opens a site by its name; `/sites/{name}/pages/…`, `/search`, `/datasets/…` and the rest open the place Hub opened there. `/apps/sites/#/{name}` is Enterprise's own and is understood. A name is a keyword its owner writes, so two sites may
have one: the older one of those the reader may read is opened, and the builder does not publish a site under a name that is in use.

### 5.6 Feeds

`/sites/{name}/api/feed/dcat-us/1.1.json`, `/dcat-ap/2.0.1.json` and `/rss/2.0` list the data and documents of the catalog, for data portals that harvest them. The templates the site's document has (`feeds`) go over Studio's own words. They do not change
which dataset it is or where its files are.

### 5.7 The builder

*Edit* opens the same page to be changed: sections, and cards in rows of up to four, chosen on the page and set in a panel beside it. Words are typed where they are read. Header, footer, colours, typefaces, groups and pages are in the panel. It saves
itself into a draft; **Publish** writes what readers get. Two tabs, a failed saving and *Check* behave as in the story builder ([ADR-384](ADR-384-studio-runs-and-builds-stories-and-instant-apps.md) §5.6).

A page is an item of its own, shared on its own. *New page* makes one and puts it in the menu.

### 5.8 Making one

*New item › Site* asks a title, an address and the groups, and opens the builder with a banner and a gallery. **Sites** is one of Studio's apps, with a home page of the member's sites.

### 5.9 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) **New sites are Enterprise's type**, not Hub's: that is the product compared with.

(b) **A section shown to some groups is hidden, not protected** (`visibility`). Its words are in the document everybody who may open the site can read. The builder says so.

(c) **Cards of Hub's own** (followers, events) are kept and not drawn. The author is told.

(d) **The style sheets of a site** (`headerCss`, `footerCss`) are kept and not applied, for ADR-384 §5.9 (e)'s reason: one could cover or imitate anything on this origin. A custom header is cleaned HTML.

(e) **A typeface of another site is not fetched.** A serif is read in Studio's serif, everything else in its sans.

(f) **The contact card opens the reader's mail program.** The server sends no mail for a visitor, and still does not since it can send some ([ADR-400](ADR-400-members-are-told-and-the-server-sends-mail.md)).

(g) **A host name of the site's own** (`customHostname`) is read, so that links to it stay in the site, and not served: that is the reverse proxy's work.

(h) **A link by an item's name** (`owner::name`) is not found: names are not unique here.

(i) **The pages stay under Studio's address.** `/sites/{name}` redirects to it, so what is in the bar can be copied and works, and says `site=` rather than `/sites/`.

(j) **The feeds list what the caller may read.** A harvester without a login gets what is public; a dataset that is not is marked `non-public` for the member who asks.

## 6. Consequences

**Positive.** An organisation can open its data to citizens from this server, on its own network, and a site copied from Enterprise or Hub opens.

**Negative.** §3's. A site over groups with more than a thousand items searches the thousand that changed last, and says so.

**State.** Documents and files in the item, as for every item. No new table. A feed is written at each request.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-264 (a document whose content is JSON), ADR-320 (words cleaned, maps drawn), ADR-384 (the builder's parts, other sites' content), ADR-287 (forms in a page).

## 9. Revisit triggers

- Esri publishes the format, or a public site has a card Studio does not know.
- Somebody has a site whose groups hold more than a thousand items.
- Somebody needs events, followers or initiatives.

## 10. Conditions

1. The screens pass the interface review (ADR-034). **DISCHARGED 2026-12-29**: the first round found two critical and seven serious faults;
   the second confirmed every repair and passed the screens. Its two small findings, both about renaming a page, are repaired too.
2. A site made in Studio is opened by ArcGIS Enterprise Sites, from an ArcGIS portal it was copied to.
