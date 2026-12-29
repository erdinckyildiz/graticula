// ArcGIS Instant Apps' settings, read, asked for and drawn — ADR-384 §5.7.
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const at = name => require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", name));
const I = at("instant-core.js"), X = at("experience-core.js");

const LAYERS = [{ id: "a", title: "Places", geometryType: "esriGeometryPoint", creates: true }, { id: "b", title: "Districts", geometryType: "esriGeometryPolygon" }];
const full = { webmap: "map1", webscene: "", title: "An app", mapItemCollection: [{ id: "m1" }, { id: "m2" }], itemCollection: [{ id: "i1" }, { id: "i2" }] };

test("an app's template is its address's, and its keyword's where the address says none", () => {
  const app = (url, ...typeKeywords) => ({ type: "Web Mapping Application", url, typeKeywords });
  assert.equal(I.templateOf(app("https://x.maps.arcgis.com/apps/instant/sidebar/index.html?appid=1")), "sidebar");
  assert.equal(I.templateOf(app("https://x/portal/apps/instant/3dviewer/index.html?appid=1")), "3dviewer");
  assert.equal(I.templateOf(app("", "instantApp", "sourceId#instant_app_interactivelegend")), "interactivelegend");
  assert.equal(I.isInstant(app("", "instantApp")), true);
  assert.equal(I.isInstant(app("https://x/apps/webappviewer/index.html?id=1", "Map")), false);
  for (const k of Object.keys(I.TEMPLATES)) {
    assert.equal(I.templateOf({ url: "https://here" + I.addressFor(k, "id1") }), k);
    assert.equal(I.templateOf({ typeKeywords: I.keywordsFor(k) }), k);
  }
});

test("a draft is kept beside what is published, with the template chosen since, and is not in what is published", () => {
  const first = I.write(null, { template: "basic", values: { title: "A", webmap: "m" }, publish: true, at: 5 });
  assert.equal(I.read(first).draft, null);
  assert.equal(first.values.datePublished, 5);
  const drafted = I.write({ ...first, folderId: "f" }, { template: "sidebar", values: { title: "B", webmap: "m" }, publish: false });
  assert.equal(drafted.folderId, "f");
  assert.equal(I.read(drafted).values.title, "A");
  assert.deepEqual(I.read(drafted).draft, { title: "B", webmap: "m" });
  assert.equal(I.read(drafted).draftTemplate, "sidebar");
  const next = I.write(drafted, { template: "sidebar", values: I.read(drafted).draft, publish: true, at: 6 });
  assert.equal(I.read(next).draft, null);
  assert.equal(next.source, "graticula-instant-sidebar");
  assert.ok(!JSON.stringify(next).includes("graticulaTemplate"));
  // An app another product made keeps the name that product gave it.
  assert.equal(I.write({ source: "abc123", values: {} }, { template: "basic", values: {}, publish: true }).source, "abc123");
  assert.equal(I.read({ values: { draft: { graticulaTemplate: "no-such" } } }).draftTemplate, "");
});

test("every template is an experience the page draws, on a screen and on a phone", () => {
  for (const k of Object.keys(I.TEMPLATES)) for (const small of [false, true]) {
    const scene = I.templateDef(k).of[0] === "scene";
    const values = scene ? { title: "S", webscene: "s1", type: "webscene" } : full;
    const { raw } = I.toExperience(k, values, { title: "An app", small, layers: LAYERS, t: s => s });
    const model = X.normalise ? X.normalise(raw) : raw;
    assert.ok(model, k);
    const page = Object.values(raw.pages)[0];
    assert.ok(page && page.layout.LARGE && raw.layouts[page.layout.LARGE], `${k} has a page`);
    if (small) assert.equal(page.layout.SMALL, page.layout.LARGE, k);
    // What a layout holds is there.
    for (const l of Object.values(raw.layouts)) for (const c of Object.values(l.content || {})) if (c.type === "WIDGET" && c.widgetId) assert.ok(raw.widgets[c.widgetId], `${k}: ${c.widgetId}`);
    for (const w of Object.values(raw.widgets)) for (const id of w.useMapWidgetIds || []) assert.ok(raw.widgets[id], `${k}: a map a widget follows`);
  }
});

test("an app with nothing to show says what it lacks", () => {
  assert.equal(I.missing("basic", {}), "map");
  assert.equal(I.missing("observer", {}), "scene");
  assert.equal(I.missing("portfolio", {}), "items");
  assert.equal(I.missing("portfolio", { groupId: "g" }), "");
  assert.equal(I.missing("compare", {}), "maps");
  assert.equal(I.missing("basic", full), "");
});

test("a look-up asks no distance, and a nearby search has one", () => {
  const near = k => Object.values(I.toExperience(k, full, { layers: LAYERS }).raw.widgets).find(w => w.uri.includes("near-me")).config.configInfo.dataSource_1.searchSettings;
  assert.equal(near("lookup").bufferDistance, 0);
  assert.equal(near("lookup").showDistanceSettings, false);
  assert.ok(near("nearby").bufferDistance > 0);
});

test("filters are conditions of the answers, and an author's quote stays inside them", () => {
  const [l] = I.filtersOf({ layerExpressions: [{ id: "a", operator: " OR ", expressions: [
    { id: 1, name: "Big", definitionExpression: "size > 5" }, { id: 2, field: "kind", type: "string" }, { id: 3, field: "n", type: "number" }, { id: 4, field: "day", type: "date" }, { id: 5, field: "bad field; --", type: "string" }] }] });
  assert.equal(l.expressions.length, 4);
  assert.equal(I.filterWhere(l, {}), "");
  assert.equal(I.filterWhere(l, { "a|2": ["O'Neil"] }), "kind IN ('O''Neil')");
  const two = I.filterWhere(l, { "a|1": true, "a|3": { from: "2", to: "" } });
  assert.match(two, /\(size > 5\)/); assert.match(two, / OR /); assert.match(two, /n >= 2/);
  assert.match(I.filterWhere(l, { "a|4": { from: "2026-12-30", to: "2026-12-31" } }), /day >= DATE '2026-12-30' AND day < DATE '2027-01-01'/);
  assert.equal(I.filterWhere(l, { "a|3": { from: "1); drop" } }), "");
});

test("a legend's classes are conditions, and a class whose field is no name is none", () => {
  const rows = I.classesOf({ type: "uniqueValue", field1: "kind", uniqueValueInfos: [{ value: "Park", label: "Parks" }, { value: "It's", label: "" }] });
  assert.equal(rows[0].where, "(kind = 'Park')");
  assert.match(rows[1].where, /It''s/);
  assert.equal(rows[1].label, "It's");
  assert.deepEqual(I.classesOf({ type: "uniqueValue", field1: "a = 1 OR b", uniqueValueInfos: [{ value: 1 }] }), []);
});

test("every setting has a label, and one that waits for another names one that is asked", () => {
  for (const k of Object.keys(I.TEMPLATES)) {
    const all = I.settingsOf(k, I.templateDef(k).of[0] === "scene").flatMap(s => s.items);
    const keys = new Set(all.map(s => s.key));
    for (const s of all) { assert.ok(s.label, `${k}.${s.key}`); if (s.when) assert.ok(keys.has(s.when), `${k}.${s.key} waits for ${s.when}`); }
  }
});

test("the further tools are drawn where ArcGIS draws them, over a map or a scene", () => {
  const all = { floorFilter: true, magnifier: true, orientedImagery: true, buffer: true, bufferColor: "#112233", bufferTransparency: 80, viewshed: true, spinGlobe: true, buildingExplorer: true };
  const uris = values => Object.values(I.toExperience("basic", values, { title: "A" }).raw.widgets).map(w => w.uri);
  const flat = uris({ webmap: "a".repeat(32), ...all }), scene = uris({ webscene: "b".repeat(32), type: "webscene", ...all });
  for (const kind of ["floors", "magnifier", "pictures", "buffer"]) { assert.ok(flat.includes(`widgets/graticula/${kind}/`), kind); assert.ok(scene.includes(`widgets/graticula/${kind}/`), kind); }
  for (const uri of ["widgets/graticula/viewshed/", "widgets/graticula/spin/", "widgets/arcgis/building-explorer/"]) { assert.ok(!flat.includes(uri), uri); assert.ok(scene.includes(uri), uri); }
  const ring = I.bufferOf(all);
  assert.equal(ring.colour, "#112233");
  assert.ok(Math.abs(ring.fill - 0.2) < 1e-9);
});

test("a map's floors are read from what the web map says of them", () => {
  const plan = I.floorsOf({ mapFloorInfo: { levelLayer: { layerId: "L", levelIdField: "LEVEL_ID", facilityIdField: "FACILITY_ID", verticalOrderField: "VERTICAL_ORDER", longNameField: "NAME" },
    facilityLayer: { layerId: "F", facilityIdField: "FACILITY_ID", nameField: "NAME", siteIdField: "SITE_ID" } } });
  assert.equal(plan.level.id, "LEVEL_ID");
  assert.equal(plan.facility.site, "SITE_ID");
  assert.equal(plan.site, null);
  assert.equal(I.floorsOf({}), null);
  assert.equal(I.floorFieldOf({ layerDefinition: { floorInfo: { floorField: "LEVEL_ID" } } }, null), "LEVEL_ID");
  assert.equal(I.floorFieldOf({}, { floorInfo: { floorField: "LEVEL_ID" } }), "LEVEL_ID");
  // It goes into a condition: what is no field's name is not one.
  assert.equal(I.floorFieldOf({ floorInfo: { floorField: "1=1 OR x" } }, null), "");
});

test("an app is written in more than one language: what a language leaves empty stays the app's own", () => {
  const values = { webmap: "a".repeat(32), title: "Parks", subtitle: "All of them", languageSwitcher: true, coverPageConfig: { title: "Parks", subtitle: "x" },
    languageSwitcherConfig: { defaultLocale: "en", locales: [{ locale: "en" }, { locale: "tr", words: { title: "Parklar", subtitle: " ", cover: { title: "Parklar" } } }, { locale: "<b>" }] } };
  assert.deepEqual(I.languagesOf(values).map(l => l.value), ["en", "tr"]);
  const tr = I.inLanguage(values, "tr");
  assert.equal(tr.title, "Parklar");
  assert.equal(tr.subtitle, "All of them");
  assert.deepEqual(tr.coverPageConfig, { title: "Parklar", subtitle: "x" });
  assert.equal(I.inLanguage(values, "en").title, "Parks");
  assert.equal(I.inLanguage({ ...values, languageSwitcher: false }, "tr").title, "Parks");
  const uris = v => Object.values(I.toExperience("basic", v, { title: "A" }).raw.widgets).map(w => w.uri);
  assert.ok(uris(values).includes("widgets/graticula/languages/"));
  // One language is nothing to choose from.
  assert.ok(!uris({ ...values, languageSwitcherConfig: { defaultLocale: "en", locales: [{ locale: "en" }] } }).includes("widgets/graticula/languages/"));
});

test("an app that cannot do its work names what is missing and where it is set", () => {
  const layer = { id: "a", title: "A", info: { geometryType: "esriGeometryPoint", fields: [] }, op: {}, creates: false };
  const lack = (k, values, ...layers) => I.missing(k, { webmap: "m", ...values }, layers.length ? layers : null);
  assert.equal(I.missing("3dviewer", { webmap: "m" }), "scene", "a map kept from another template is no scene");
  assert.equal(I.sourceOf("3dviewer", { webmap: "m" }).type, "WEB_SCENE");
  assert.equal(lack("countdown", {}), "order");
  assert.equal(lack("countdown", { countdownField: { layers: [{ id: "a", fields: ["n"] }] } }), "");
  assert.equal(lack("slider", { sliderBy: "numeric" }), "numbers");
  assert.equal(lack("slider", {}, layer), "time");
  assert.equal(lack("slider", {}, { ...layer, info: { timeInfo: { startTimeField: "t" } } }), "");
  assert.equal(lack("slider", {}), "", "layers that were not read are not judged");
  assert.equal(lack("imageryviewer", {}, layer), "imagery");
  assert.equal(lack("imageryviewer", {}, { ...layer, op: { url: "https://x/ImageServer" } }), "");
  assert.equal(lack("charts", {}, layer), "charts");
  assert.equal(lack("attachmentviewer", {}, layer), "files");
  assert.equal(lack("reporter", {}, layer), "report");
  assert.equal(lack("reporter", {}, { ...layer, creates: true }), "");
  for (const k of ["map", "scene", "maps", "items", "order", "numbers", "time", "imagery", "charts", "files", "report"]) assert.ok(I.LACKS[k][0].endsWith("."), k);
});

test("a map with no time is drawn without its slider for a reader", () => {
  const has = (k, noBar) => Object.values(I.toExperience(k, full, { layers: LAYERS, noBar }).raw.widgets).some(w => w.uri.includes("timeline") && Object.values(I.toExperience(k, full, { layers: LAYERS, noBar }).raw.layouts).some(l => Object.values(l.content).some(c => c.widgetId === w.id)));
  assert.equal(has("imageryviewer", false), true);
  assert.equal(has("imageryviewer", true), false);
});

test("a field is called what a reader is to call it, and a table leaves the server's own fields out", () => {
  const f = (name, alias, type = "esriFieldTypeInteger") => ({ name, alias, type });
  assert.equal(I.fieldLabel(f("built", "built")), "Built");
  assert.equal(I.fieldLabel(f("year_built")), "Year built");
  assert.equal(I.fieldLabel(f("built", "Year it was built")), "Year it was built");
  assert.equal(I.fieldLabel(f("POP2020", "POP2020")), "POP2020");
  assert.equal(I.fieldLabel(f("n", "n"), { fieldInfos: [{ fieldName: "N", label: "Visitors" }] }), "Visitors");
  const info = { objectIdField: "objectid", globalIdField: "globalid", editFieldsInfo: { creatorField: "created_by" }, fields: [f("objectid", "", "esriFieldTypeOID"), f("globalid", "", "esriFieldTypeGlobalID"), f("created_by"), f("Shape__Area"), f("name", "name", "esriFieldTypeString")] };
  assert.deepEqual(I.tableFieldsOf(info), [{ name: "name", alias: "Name", visible: true }]);
});

test("every template has a drawing and stands in one group of the lists", () => {
  const all = I.GROUPS.flatMap(([, keys]) => keys);
  assert.deepEqual([...all].sort(), Object.keys(I.TEMPLATES).sort());
  assert.equal(new Set(all).size, all.length);
  for (const k of all) assert.match(I.sketchOf(k), /^<svg [^>]*aria-hidden="true"[^>]*>.+<\/svg>$/, k);
});
