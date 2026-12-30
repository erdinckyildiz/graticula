// A site's and a page's document, read and changed — ADR-386.
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const S = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "site-core.js"));

const site = (sections, more = {}) => ({ ...more, values: { ...(more.values || {}), layout: { sections } } });
const row = (...cards) => ({ rows: [{ cards }] });

test("a new site and a new page are ones this file reads", () => {
  const s = S.blank("site", "Open data", { name: "open-data", groups: ["g1"] });
  assert.equal(S.readable(s), true);
  assert.equal(S.nameOf(s), "open-data");
  assert.deepEqual(S.groupsOf(s), ["g1"]);
  assert.deepEqual(S.sectionsOf(s).map(x => x.rows.map(r => r.cards.map(c => c.kind))), [[["banner"]], [["text"], ["gallery"]]]);
  assert.deepEqual(S.checks(s, "site"), []);
  assert.deepEqual(S.collectionsOf(s).map(c => c.key), ["dataset", "document", "appAndMap"]);
  const p = S.blank("page", "Çevre Raporu", { site: { id: "a", title: "Open data" } });
  assert.equal(p.values.slug, "cevre-raporu");
  assert.deepEqual(S.checks(p, "page"), []);
  assert.equal(S.readable({}), false);
  assert.equal(S.readable(null), false);
});

test("every card that can be made is of the kind it was made as", () => {
  for (const k of S.KINDS) assert.equal(S.kindOf(S.make(k)), k);
  assert.equal(S.kindOf({ component: { name: "something-new", settings: {} } }), "unknown");
  assert.equal(S.kindOf({ component: { name: "arcgis-hub-gallery-card", settings: { targetEntity: "event" } } }), "events");
});

test("a text card is HTML kept to formatting, or Markdown", () => {
  const t = S.html('<style>.x{color:red}</style><h2 class="text-center evil" onclick="x()">A</h2><a class="btn btn-primary" href="javascript:alert(1)">B</a><div class="col-xs-12 col-md-4 row">C</div><script>x</script>');
  assert.match(t, /<h2 class="hbCentre">A<\/h2>/);
  assert.match(t, /<a class="hbBtn hbStrong">B<\/a>/);
  assert.match(t, /<div class="hbRow hbCol4">C<\/div>/);
  assert.doesNotMatch(t, /onclick|javascript|evil|color:red|script/);
  const m = S.html("# Rivers\n\nThe **long** one, [here](https://example.com).\n\n- a\n- b\n\n1. x\n\n> said\n\n---\n<not a tag");
  assert.match(m, /<h1>Rivers<\/h1>/);
  assert.match(m, /<strong>long<\/strong>/);
  assert.match(m, /<a href="https:\/\/example\.com">here<\/a>/);
  assert.match(m, /<ul><li>a<\/li><li>b<\/li><\/ul>/);
  assert.match(m, /<ol><li>x<\/li><\/ol>/);
  assert.match(m, /<blockquote><p>said<\/p><\/blockquote>/);
  assert.match(m, /<hr>/);
  assert.match(m, /&lt;not a tag/);
  assert.doesNotMatch(S.html("[x](javascript:alert(1))"), /javascript/);
});

test("a link inside a site goes to its place, whichever way it was written", () => {
  const d = { values: { defaultHostname: "data-org.hub.arcgis.com", customHostname: "data.city.example" } };
  assert.deepEqual(S.whereTo("/pages/about", d), { page: "about" });
  assert.deepEqual(S.whereTo("https://data.city.example/pages/about?x=1", d), { page: "about" });
  assert.deepEqual(S.whereTo("/search?q=water&collection=Dataset", d), { search: { q: "water", collection: "dataset", tag: "" } });
  assert.deepEqual(S.whereTo("https://data-org.hub.arcgis.com/datasets/org::name-0123456789abcdef0123456789abcdef_3", d), { item: "0123456789abcdef0123456789abcdef", layer: 3 });
  assert.deepEqual(S.whereTo("https://elsewhere.example/pages/about", d), { href: "https://elsewhere.example/pages/about" });
  assert.deepEqual(S.whereTo("/", d), { home: true });
  assert.deepEqual(S.whereTo("#top", d), { anchor: "top" });
  assert.equal(S.whereTo("javascript:alert(1)", d), null);
  assert.deepEqual(S.whereTo("mailto:a@b.example", d), { href: "mailto:a@b.example" });
  for (const to of [{ page: "a b" }, { item: "abc", layer: 0 }, { search: { q: "x y", collection: "dataset" } }, { home: true }]) {
    const back = S.placeOf(S.fragment(to));
    if (to.page) assert.equal(back.page, to.page);
    if (to.item) assert.deepEqual(back, to);
    if (to.search) assert.equal(back.search.q, "x y");
    if (to.home) assert.deepEqual(back, to);
  }
  assert.deepEqual(S.placeOf("#/pages/%E0%A4%A"), { home: true });
});

test("the catalog's groups are read from either catalog and written to both", () => {
  assert.deepEqual(S.groupsOf({ catalog: { groups: ["a", "b", "a"] } }), ["a", "b"]);
  assert.deepEqual(S.groupsOf({ catalogV2: { scopes: { item: { filters: [{ predicates: [{ group: ["a"] }] }] } } } }), ["a"]);
  assert.deepEqual(S.groupsOf({ catalogV2: { scopes: { item: { filters: [{ predicates: [{ group: { any: ["a", "x\" OR 1"] } }] }] } } } }), ["a"]);
  const d = { catalog: { groups: ["a"] } };
  S.setGroups(d, ["b", "c"]);
  assert.deepEqual(d.catalog.groups, ["b", "c"]);
  assert.deepEqual(S.groupsOf(d), ["b", "c"]);
});

test("a gallery's question is read, and written back the same", () => {
  const a = S.askOf({ query: { filters: [{ predicates: [{ id: { any: ["x_0", "y"] } }] }] }, sortField: "manual", limit: 100, shouldLimitResults: true });
  assert.deepEqual([a.chosen, a.ids, a.sort, a.limit], [true, ["x", "y"], "manual", 100]);
  const b = S.askOf({ query: { filters: [{ predicates: [{ type: { any: ["$app", "Storymap", "Dashboard"] } }] }, { predicates: [{ group: { any: ["g"] } }] }] }, sortField: "numviews", sortOrder: "desc", limit: 16 });
  assert.equal(b.chosen, false);
  assert.ok(b.types.includes("Dashboard") && b.types.includes("Web Experience") && !b.types.includes("Web Map"));
  assert.deepEqual([b.groups, b.sort, b.down], [["g"], "numViews", true]);
  const set = {};
  S.writeAsk(set, b);
  assert.deepEqual(S.askOf(set), b);
});

test("a search narrows what was read, and a match in the name comes first", () => {
  const items = [{ id: "1", title: "Roads", type: "Feature Service", tags: ["transport"], modified: 3, snippet: "near water" }, { id: "2", title: "Water mains", type: "Feature Service", tags: ["water"], modified: 1 }, { id: "3", title: "Water plan", type: "PDF", tags: [], modified: 2 }];
  const c = S.collectionsOf({});
  assert.deepEqual(S.pick(items, { q: "water" }, c).map(i => i.id), ["3", "2", "1"]);
  assert.deepEqual(S.pick(items, { q: "water", collection: "dataset" }, c).map(i => i.id), ["2", "1"]);
  assert.deepEqual(S.pick(items, { tag: "water" }, c).map(i => i.id), ["2"]);
  assert.deepEqual(S.pick(items, { sort: "title" }, c).map(i => i.id), ["1", "2", "3"]);
  assert.deepEqual(S.counts(items, i => i.type), [["Feature Service", 2], ["PDF", 1]]);
});

test("cards are added, widened, moved and taken away, and a row never holds more than twelve", () => {
  const d = site([row(S.make("text")), { rows: [] }]), wide = () => S.sectionsOf(d).map(s => s.rows.map(r => r.cards.map(c => c.width)));
  assert.deepEqual(S.addBeside(d, [0, 0, 0], S.make("stat")), [0, 0, 1]);
  assert.deepEqual(wide(), [[[6, 6]], []]);
  assert.deepEqual(S.addBeside(d, [0, 0, 1], S.make("stat")), [0, 0, 2]);
  assert.deepEqual(wide()[0], [[4, 4, 4]]);
  assert.equal(S.resize(d, [0, 0, 0], 1), true);
  assert.deepEqual(wide()[0], [[5, 3, 4]]);
  assert.equal(S.resize(d, [0, 0, 1], -1), true);
  assert.equal(S.resize(d, [0, 0, 1], -1), false);
  assert.deepEqual(S.moveCard(d, [0, 0, 2], 1), [0, 1, 0]);
  assert.deepEqual(wide()[0], [[6, 6], [12]]);
  assert.deepEqual(S.moveCard(d, [0, 1, 0], 1), [1, 0, 0]);
  assert.equal(S.moveCard(d, [1, 0, 0], 1), null);
  S.removeCard(d, [0, 0, 0]);
  assert.deepEqual(wide(), [[[12]], [[12]]]);
  S.removeCard(d, [0, 0, 0]);
  assert.deepEqual(wide(), [[], [[12]]]);
  const full = site([row(...[1, 2, 3, 4].map(() => S.make("text")))]);
  assert.equal(S.addBeside(full, [0, 0, 0], S.make("text")), null);
});

test("a theme's words are readable on their ground, and colours that are not colours are dropped", () => {
  const t = S.themeOf({ values: { theme: { body: { background: "#ffffff", text: "#fefefe", link: "#ffff00" }, header: { background: "url(x)", text: "red;x" }, fonts: { base: { family: "Merriweather" }, heading: { family: "Open Sans" } } } } });
  const C = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "story-core.js"));
  assert.ok(C.contrast(t.body.text, "#ffffff") >= 4.5);
  assert.ok(C.contrast(t.body.link, "#ffffff") >= 4.5);
  assert.equal(t.header.background, "#ffffff");
  assert.deepEqual(t.fonts, { base: "serif", heading: "sans" });
  const s = S.styleOf({ style: { color: "expression(1)", background: { color: "#000000", image: "https://x.example/a.jpg", transparency: 25, isUrl: true, position: { x: "center", y: "evil" } } } });
  assert.deepEqual([s.ink, s.ground, s.seen, s.place], ["", "#000000", 0.75, "center center"]);
});

test("both of the figure cards are one figure", () => {
  const a = S.statOf({ url: "https://h/FeatureServer/0", statFieldName: "POP", statType: "sum", title: "People", trailingText: "in all", decimalPlaces: 0 });
  assert.deepEqual([a.typed, a.url, a.field, a.stat, a.title, a.after, a.decimals], [false, "https://h/FeatureServer/0", "POP", "sum", "People", "in all", 0]);
  const b = S.statOf({ type: "dynamic", cardTitle: "Crime", dynamicMetric: { serviceUrl: "https://h/FeatureServer", layerId: "0", field: "OBJECTID", statistic: "count" } });
  assert.deepEqual([b.typed, b.url, b.stat, b.title], [false, "https://h/FeatureServer/0", "count", "Crime"]);
  assert.equal(S.statOf({ type: "static", value: "42" }).typed, true);
});

test("a section for some groups says which, and what is missing is said before publishing", () => {
  assert.deepEqual(S.onlyOf({ visibility: { access: "group", groups: ["g", { id: "h" }] } }), ["g", "h"]);
  assert.equal(S.onlyOf({ visibility: { access: "default" } }), null);
  const d = site([row(S.make("image"), S.make("map"), S.make("contact"))]);
  assert.deepEqual(S.checks(d, "page").map(c => c.why), ["no-file", "no-item", "no-link"]);
  assert.deepEqual(S.checks(d, "site").map(c => c.why).at(-1), "no-groups");
});

test("an item's keywords carry its address and its draft, and keep the rest", () => {
  const k = S.keywords(["Hub", "hubsubdomain|old", "mine"], { name: "new", draft: true });
  assert.deepEqual(k, ["Hub", "mine", "hubsubdomain|new", "state:hasUnpublishedChanges"]);
  assert.equal(S.hasDraft(k), true);
  assert.equal(S.hasDraft(S.keywords(k, { draft: false })), false);
  assert.equal(S.draftOf(["draft-5.json", "draft-12.json", "x.json"]), "draft-12.json");
  assert.equal(S.draftOf(["x.json"]), null);
  assert.equal(S.nameWhy("open-data"), null);
  assert.equal(S.nameWhy("Open data"), "letters");
  assert.equal(S.nameWhy("../x"), "letters");
  assert.equal(S.nameWhy(""), "empty");
});

test("words edited on the page go back to the document with the author's own classes", () => {
  const shown = S.html('<div class="row"><div class="col-md-6"><a class="btn btn-primary btn-lg" href="/search">Go</a></div></div><p class="text-center lead">x</p>');
  assert.match(shown, /hbCol6/);
  const kept = S.unhtml(shown);
  assert.match(kept, /class="row"/); assert.match(kept, /col-md-6/); assert.match(kept, /btn btn-primary btn-lg/); assert.match(kept, /text-center lead|lead text-center/);
  assert.equal(S.html(kept), shown);
});

test("a group is a place to search in", () => {
  assert.equal(S.placeOf("#/search?group=abc1").search.group, "abc1");
  assert.equal(S.placeOf('#/search?group=a"b').search.group, "");
});
