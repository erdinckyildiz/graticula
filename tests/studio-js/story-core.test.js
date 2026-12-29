// ArcGIS StoryMaps' document, read and changed — ADR-384.
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const S = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "story-core.js"));

const last = (doc, kind, given) => { const id = S.make(doc, kind, given); S.insert(doc, doc.root, id); return id; };

test("a new document of each kind is one this file reads", () => {
  for (const kind of ["story", "briefing", "collection"]) {
    const doc = S.blank(kind, "Rivers");
    assert.equal(S.kindOf(doc), kind);
    assert.equal(S.themeOf(doc).id, "summit");
    assert.deepEqual(S.sweep(S.copy(doc)), [], kind);
    const swept = S.copy(doc);
    S.sweep(swept);
    assert.deepEqual(Object.keys(swept.nodes).sort(), Object.keys(doc.nodes).sort(), kind);
  }
  assert.equal(S.kindOf({ root: "n-x", nodes: {} }), null);
  assert.equal(S.kindOf(null), null);
});

test("every block that can be made is reached from the story, and nothing it needs is swept", () => {
  const doc = S.blank("story");
  const made = ["paragraph", "h2", "bullet-list", "quote", "button", "separator", "code", "table", "sidecar", "slideshow", "timeline", "tour", "large-number", "grid", "quiz"].map(k => last(doc, k));
  last(doc, "image", { resource: S.addResource(doc, { type: "image", data: { resourceId: "a.png", provider: "item-resource", width: 1, height: 1 } }) });
  last(doc, "webmap", { itemId: "abc" });
  const before = Object.keys(doc.nodes).length, files = Object.keys(doc.resources).length;
  assert.deepEqual(S.sweep(doc), []);
  assert.equal(Object.keys(doc.nodes).length, before);
  assert.equal(Object.keys(doc.resources).length, files);
  const kids = S.childrenOf(doc, doc.root).map(k => doc.nodes[k].type);
  assert.equal(kids[0], "storycover");
  assert.equal(kids.at(-1), "credits");
  assert.ok(made.every(id => S.homeOf(doc, id).owner === doc.root));
});

test("a block taken away takes what only it used, and names the files nothing uses", () => {
  const doc = S.blank("story");
  const r = S.addResource(doc, { type: "image", data: { resourceId: "a.png", provider: "item-resource" } });
  const one = last(doc, "image", { resource: r }), two = S.duplicate(doc, one);
  assert.notEqual(one, two);
  S.remove(doc, one);
  assert.ok(doc.resources[r], "the copy still shows it");
  const h = S.homeOf(doc, two);
  h.items.splice(h.at, 1);
  assert.deepEqual(S.sweep(doc), ["a.png"]);
  assert.equal(doc.resources[r], undefined);
});

test("a block moves among its neighbours, never past the cover or the credits", () => {
  const doc = S.blank("story");
  const first = S.readStory(doc).blocks[0], second = last(doc, "h2");
  assert.equal(S.move(doc, second, -1), true);
  assert.deepEqual(S.readStory(doc).blocks, [second, first]);
  assert.equal(S.move(doc, second, -1), false);
  assert.equal(S.move(doc, first, 1), false);
});

test("words keep what the editor writes and lose everything else", () => {
  assert.equal(S.words('a <strong onclick="x()">b</strong><script>alert(1)</script> & <img src=x onerror=y>c'), "a <strong>b</strong> &amp; c");
  assert.equal(S.words('<a href="javascript:alert(1)">x</a> <a href="https://a.example/?q=1&amp;r=2">y</a>'), 'x <a href="https://a.example/?q=1&amp;r=2" target="_blank" rel="noopener noreferrer">y</a>');
  assert.equal(S.words('<a href="#ref-n-abc123">down</a>'), '<a href="#ref-n-abc123">down</a>');
  assert.equal(S.words("<strong>open"), "<strong>open</strong>");
  assert.match(S.words('<span class="sm-text-color-562FA1">x</span>'), /style="color:#562fa1"/);
  assert.match(S.words('<span class="sm-text-color-themeColor2">x</span>'), /var\(--st-c2\)/);
  assert.match(S.words('<span class="sm-text-color-red;background:url(x)">x</span>'), /color:inherit/);
  assert.match(S.words('<span data-action-type="attachment-action" id="a-1">see</span>'), /<button type="button" class="stAct" data-action="a-1">see<\/button>/);
});

test("words written back are the document's own markup", () => {
  for (const html of ['plain', '<strong>a</strong> and <em>b</em>', '<span class="sm-text-color-562FA1">x</span>', '<a href="https://a.example/" target="_blank" rel="noopener noreferrer">y</a>',
    '<li>one</li><li>two</li>', '<span data-action-type="attachment-action" id="a-1">see</span>']) assert.equal(S.unwords(S.words(html)), html);
  assert.equal(S.unwords("<b>x</b><i>y</i><br>"), "<strong>x</strong><em>y</em>");
  assert.deepEqual(S.customColours('<span class="sm-text-color-562FA1">x</span>'), ["562FA1"]);
});

test("a slide's areas are placed by its layout", () => {
  assert.deepEqual(S.slideGrid("double", "3-7", 2).items, [{ c0: 0, c1: 3, r0: 0, r1: 1 }, { c0: 3, c1: 10, r0: 0, r1: 1 }]);
  assert.deepEqual(S.slideGrid("flexible", { cols: 3, rows: 1, items: [{ colStart: 0, colEnd: 1, rowStart: 0, rowEnd: 1 }, { colStart: 1, colEnd: 9, rowStart: 0, rowEnd: 1 }] }, 2).items[1], { c0: 1, c1: 3, r0: 0, r1: 1 });
  const doc = S.blank("briefing", "B");
  const slides = S.readSlides(doc);
  assert.deepEqual(slides.map(s => s.layout), ["cover", "single"]);
  const id = S.addSlide(doc, "double");
  const a = S.make(doc, "paragraph"), b = S.make(doc, "paragraph");
  S.insert(doc, id, a, null, "0");
  S.insert(doc, id, b, null, "1");
  S.setLayout(doc, doc.nodes[id], "single");
  assert.deepEqual(S.readSlides(doc)[2].areas[0].ids, [a, b], "nothing is lost when an area goes");
});

test("a map's own settings are over its resource's", () => {
  const doc = S.blank("story");
  const id = last(doc, "webmap", { itemId: "abc", layers: [{ id: "l1", title: "One", visible: true }] });
  doc.nodes[id].data.mapLayers = [{ id: "l1", title: "One", visible: false }];
  doc.nodes[id].data.extent = { xmin: 0, ymin: 0, xmax: 1, ymax: 1, spatialReference: { wkid: 4326 } };
  const m = S.mapOf(doc, id);
  assert.equal(m.itemId, "abc");
  assert.equal(m.layers[0].visible, false);
  assert.equal(m.extent.xmax, 1);
  assert.equal(m.scene, false);
});

test("an express map's drawings are shapes in degrees with their pop-ups", () => {
  const got = S.drawingsOf({ drawings: { a: { type: "POINT_REGULAR", nodes: [{ lat: 1, long: 2 }] }, b: { type: "POLYGON", nodes: [{ lat: 0, long: 0 }, { lat: 1, long: 0 }, { lat: 1, long: 1 }] }, c: { type: "LINE", nodes: [] } },
    groups: [{ drawingIds: ["b", "a"] }], popups: { a: { title: "Here", description: "<b>x</b>" } } });
  assert.deepEqual(got.map(g => [g.id, g.shape]), [["b", "polygon"], ["a", "point"]]);
  assert.deepEqual(got[1].at, [[2, 1]]);
  assert.equal(got[1].title, "Here");
});

test("a tour's places have their points", () => {
  const doc = S.blank("story");
  const id = last(doc, "tour");
  const p = S.addPlace(doc, id, null, [32.8, 39.9]);
  const t = S.tourOf(doc, id);
  assert.equal(t.places.length, 2);
  assert.deepEqual(t.places[1].at, [32.8, 39.9]);
  assert.equal(t.places[1].id, p.id);
  assert.equal(t.guided, true);
});

test("a video's page is framed by its player, and embedly is not asked", () => {
  assert.equal(S.framedUrl("https://www.youtube.com/watch?v=SYCudwBWLDk"), "https://www.youtube-nocookie.com/embed/SYCudwBWLDk");
  assert.equal(S.framedUrl("https://youtu.be/SYCudwBWLDk"), "https://www.youtube-nocookie.com/embed/SYCudwBWLDk");
  assert.equal(S.framedUrl("https://vimeo.com/12345"), "https://player.vimeo.com/video/12345");
  assert.equal(S.framedUrl("http://plain.example/"), "");
  assert.equal(S.framedUrl("javascript:alert(1)"), "");
  const e = S.embedOf({ url: "https://www.youtube.com/watch?v=SYCudwBWLDk", embedSrc: "https://cdn.embedly.com/widgets/media.html?src=https%3A%2F%2Fwww.youtube.com%2Fembed%2FSYCudwBWLDk%3Ffeature%3Doembed" });
  assert.equal(e.frame, "https://www.youtube-nocookie.com/embed/SYCudwBWLDk");
});

test("the item's keywords say draft, published and changed since", () => {
  const first = S.keywords(["mine", "StoryMap"], { kind: "story", draft: "draft_1.json", at: 5 });
  assert.ok(first.includes("mine") && first.includes("smstatusdraft") && first.includes("smdraftresourceid:draft_1.json"));
  const out = S.keywords(first, { kind: "story", draft: "draft_1.json", published: true, at: 6 });
  assert.ok(out.includes("smstatuspublished") && out.includes("smpublisheddate:6") && !out.includes("smstatusdraft"));
  const again = S.keywords(out, { kind: "story", draft: "draft_2.json", at: 7 });
  assert.ok(again.includes("smstatusunpublishedchanges") && again.includes("smpublisheddate:6") && !again.includes("smstatuspublished"));
  assert.equal(again.filter(k => k.startsWith("smdraftresourceid:")).length, 1);
  assert.equal(S.draftOf(again, ["draft_1.json"]), "draft_2.json");
  assert.equal(S.draftOf(["smdraftresourceid:draft_1234567890123.json"], ["draft_1234567890999.json", "draft_1234567890123.json"]), "draft_1234567890123.json");
  assert.equal(S.draftOf([], ["draft_1234567890123.json", "draft_1234567890999.json"]), "draft_1234567890999.json");
});

test("every theme's words read on its paper and its panel, and an author's accent is made to", () => {
  for (const [id, t] of Object.entries(S.THEMES)) {
    for (const c of [t.ink, t.muted, t.accent, ...t.c]) for (const on of [t.paper, t.panel]) assert.ok(S.contrast(c, on) >= 4.5, `${id} ${c} on ${on}: ${S.contrast(c, on).toFixed(2)}`);
    assert.ok(S.contrast(t.accent, t.on) >= 4.5, `${id} button`);
  }
  assert.ok(S.contrast(S.readable("#ffee00", "#ffffff"), "#ffffff") >= 4.5);
  assert.ok(S.contrast(S.readable("#000033", "#14171c"), "#14171c") >= 4.5);
});

test("what an author can mend is listed by block", () => {
  const doc = S.blank("story");
  const image = last(doc, "image", { resource: S.addResource(doc, { type: "image", data: { resourceId: "a.png", provider: "item-resource" } }) });
  const button = last(doc, "button");
  const found = S.checks(doc);
  assert.ok(found.some(c => c.id === image && c.what === "no-alt"));
  assert.ok(found.some(c => c.id === button && c.what === "no-link"));
  assert.ok(found.some(c => c.what === "no-title"));
});

test("what its author never filled is nothing to a reader, and is said once to the author", () => {
  const doc = S.blank("story");
  const what = id => S.checks(doc).filter(c => c.id === id).map(c => c.what);
  const heading = last(doc, "h2"), table = last(doc, "table"), gallery = last(doc, "gallery"), sidecar = last(doc, "sidecar"), line = last(doc, "timeline"), quiz = last(doc, "quiz"), tour = last(doc, "tour");
  for (const id of [heading, table, gallery, sidecar, line, quiz, tour]) assert.equal(S.bare(doc, id), true, S.nodeOf(doc, id).type);
  assert.deepEqual(what(heading), ["no-words"]);
  for (const id of [table, gallery, sidecar, line]) assert.deepEqual(what(id), ["no-content"]);
  assert.equal(S.checks(doc).filter(c => S.childrenOf(doc, line).includes(c.id)).length, 0);
  assert.deepEqual(what(quiz), ["no-question", "no-answer"]);
  assert.deepEqual(what(tour), ["no-place", "no-point"]);
  assert.equal(S.bare(doc, last(doc, "separator")), false);

  // One event of two with words: the timeline is shown, and the other event is the one to fill.
  const [first, second] = S.childrenOf(doc, line);
  doc.nodes[S.childrenOf(doc, first)[0]].data.text = "1923";
  assert.equal(S.bare(doc, line), false);
  assert.deepEqual(what(second), ["no-content"]);
  doc.nodes[table].data.cells[1][1].value = "4";
  assert.equal(S.bare(doc, table), false);
});

test("a question is asked once it has words, two answers with words and a right one", () => {
  const doc = S.blank("story"), quiz = last(doc, "quiz"), [q] = S.childrenOf(doc, quiz), x = S.questionOf(doc, q);
  doc.nodes[x.prompt].data.text = "Which is the longest?";
  doc.nodes[x.options[0]].data.text = "The Nile";
  assert.equal(S.bare(doc, quiz), true);
  doc.nodes[x.options[1]].data.text = "The Rhine";
  assert.equal(S.bare(doc, quiz), false);
  assert.deepEqual(S.checks(doc).filter(c => c.id === quiz), []);
  doc.nodes[q].data.correctOptions = [];
  assert.deepEqual(S.checks(doc).filter(c => c.id === quiz).map(c => c.what), ["no-right"]);
});

test("a slide of a briefing with nothing on it is one to fill", () => {
  const doc = S.blank("briefing");
  S.addSlide(doc, "single", 1);
  const slide = S.readSlides(doc)[1];
  assert.deepEqual(S.checks(doc).filter(c => c.id === slide.id).map(c => c.what), ["no-content"]);
  doc.nodes[slide.title].data.text = "Where we are";
  assert.deepEqual(S.checks(doc).filter(c => c.id === slide.id), []);
});

test("a collection's file is named by its file until its author names it", () => {
  const doc = S.blank("collection"), ui = S.readCollection(doc).ui;
  const r = S.addResource(doc, { type: "file-item", data: { resourceId: "x.pdf", provider: "item-resource", name: "Collection days.pdf" } });
  doc.nodes[ui].data.items = [{ resourceId: r }, { resourceId: r, customTitle: "Days" }];
  const [a, b] = S.readCollection(doc).items;
  assert.equal(a.type, "file-item");
  assert.equal(a.title, "Collection days");
  assert.equal(b.title, "Days");
  assert.deepEqual(S.sweep(doc), []);
  assert.ok(doc.resources[r]);
});

test("an entry that is a block of the collection's own keeps its block", () => {
  const doc = S.blank("collection"), ui = S.readCollection(doc).ui;
  const id = S.make(doc, "embed", { url: "https://example.org/a", title: "A page" });
  doc.nodes[ui].data.items = [{ nodeId: id }];
  S.sweep(doc);
  assert.ok(doc.nodes[id]);
  assert.equal(S.readCollection(doc).items[0].url, "https://example.org/a");
  assert.equal(S.variantOf(["StoryMap", "storymapcollection"]), "collection");
  assert.equal(S.variantOf(["StoryMap", "storymapbriefing"]), "briefing");
  assert.equal(S.variantOf(["StoryMap"]), "story");
});
