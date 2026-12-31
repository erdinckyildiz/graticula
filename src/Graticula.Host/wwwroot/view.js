// The layer viewer's behaviour. OpenLayers, vendored, no runtime third party.
//
// Addressed as ?service=hosted/name&layer=0. Without a layer id the service's
// layers become a picker rather than a stack — a service's layers are alternatives
// to look at, not a composition (ADR-020 §4b).

const QUERY = new URLSearchParams(location.search);
const SERVICE = QUERY.get("service") || "";
const LAYER = QUERY.get("layer");
const WEB_MERCATOR = "EPSG:3857";

/*
  Which face of the service is drawn, and it decides who does the drawing.

  <b>This viewer only knew FeatureServer until 2026-08-21.</b> It fetches EsriJSON
  and OpenLayers draws it here, with a style chosen here. `face=mapserver` asks the
  server for a picture instead: the symbology is ADR-033's stored document, the
  labels are ADR-041's placement, and what arrives is pixels.

  <b>Having both against one layer is the point.</b> Two faces that disagree about
  one layer is the defect class correctness gate 2 existed to find, and it found four
  of them by hand on 2026-08-20. This makes the comparison a click.
*/
const FACE = (QUERY.get("face") || "").toLowerCase() === "mapserver"
  ? "MapServer"
  : "FeatureServer";

const $ = id => document.getElementById(id);

function problem(title, detail, actions = "") {
  // A full hairline and an icon rather than a one-sided red bar (UX sweep M6); the ways on, when there are any, under it.
  $("note").innerHTML = `<svg class="i" aria-hidden="true"><use href="#i-alert"/></svg><div class="body"><b>${
    escape(title)}</b>${detail}${actions ? `<div class="acts">${actions}</div>` : ""}</div>`;
  $("note").className = "on";

  /*
    <b>Said to the operator's log as well as to the reader on the page.</b> The SDK
    resolves its own load failures internally, so a service answering an error envelope
    inside an HTTP 200 — this server's convention everywhere — produces no window error
    for `report.js` to catch. This is the only path by which *the viewer could not draw
    the layer* reaches the server at all. ADR-045.

    <b>Wrapped, because a reporter that throws would turn one failure into two.</b>
  */
  try {
    if (window.reportStudio) {
      window.reportStudio("viewer", title, { detail: String(detail).slice(0, 800) });
    }
  } catch (ignored) {
    // The page is already telling the reader. Nothing more to do.
  }
}

function escape(value) {
  return String(value ?? "").replace(/[&<>"']/g,
    c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
}

const serviceUrl = () =>
  `${location.origin}/rest/services/${SERVICE.split("/").map(encodeURIComponent).join("/")}`;

// ------------------------------------------------------------------- the ground
//
// The same public-domain files the console's map panel uses: Natural Earth 1:110m
// countries and lakes, plus a graticule. Read as EPSG:4326 and projected here,
// which is what `dataProjection` is for.

function groundLayer(file, style, options = {}) {
  return new ol.layer.Vector({
    source: new ol.source.Vector({
      url: `${location.origin}/console/${file}`,
      format: new ol.format.GeoJSON({
        dataProjection: "EPSG:4326",
        featureProjection: WEB_MERCATOR,
      }),
      attributions: "Natural Earth (public domain)",
    }),
    style,
    ...options,
  });
}

/*
  <b>Country names, and enough contrast to read as a map.</b> The first version had
  neither: pale beige land on pale blue water with no text anywhere, which is a
  diagram of the world rather than a map of it. Muting the ground so the data stands
  out was right in intent and went too far — you cannot tell where you are looking
  without names, and everything being one value makes borders disappear.

  Labels are declutter-ed and resolution-gated. A country name is useful while a
  country is on screen and meaningless at street zoom, and OpenLayers' declutter
  keeps them from overprinting each other.
*/
// <b>Warmer land against a bluer sea, and country edges dark enough to be edges.</b>
// The first pass had land and water within a few percent of each other in
// lightness, which is why it read as one flat wash: borders vanished and the eye
// had nothing to hold. These are still quiet — the data carries the only saturated
// colour on the page — but they are separable.
const LAND = "#f0e8d8";
const LAND_EDGE = "#8d9c95";
const WATER = "#bfd6e2";
const LABEL = "#4e5c57";

// Roughly: names appear once the view is continental, and go when it is regional.
// Resolution is metres per pixel in 3857.
const NAME_FROM = 200;
const NAME_TO = 40000;

const countries = groundLayer("ground-countries.geojson", (feature, resolution) => {
  /*
    <b>Natural Earth steps back the moment there is better data.</b> Asked for
    "OpenLayers instead of Natural Earth", and those are not alternatives —
    OpenLayers draws, Natural Earth is drawn. What the request means is *stop showing
    me the coarse outline*, and the answer is: when imported tiles are the ground,
    this drops to land against sea and nothing else. No country lines to compete with
    district lines, no country names over a city.

    It cannot be dropped entirely. Nothing else here supplies the land/water
    silhouette — OSM boundary lines on an empty field are lines on an empty field —
    and importing a world coastline is another fifty megabytes for something already
    solved in 172 KB.
  */
  const style = [new ol.style.Style({
    fill: new ol.style.Fill({ color: LAND }),
    stroke: new ol.style.Stroke({ color: LAND_EDGE, width: 0.8 }),
  })];

  if (resolution > NAME_FROM && resolution < NAME_TO) {
    style.push(new ol.style.Style({
      text: new ol.style.Text({
        text: feature.get("name") || "",
        font: "600 11px system-ui, sans-serif",
        fill: new ol.style.Fill({ color: LABEL }),
        stroke: new ol.style.Stroke({ color: "rgba(255,255,255,0.85)", width: 2.5 }),
        overflow: false,
      }),
    }));
  }

  return style;
}, { declutter: true });

/*
  Cities and rivers, and what was left out.

  <b>Measured before choosing.</b> Natural Earth's 10m provinces are 21 MB trimmed
  and its 10m roads 16 MB — not console assets. The 50m provinces are 1.2 MB but
  carry 294 subdivisions worldwide, so Turkey's provinces are not in them at all.
  Cities are 964 KB for 7,342 named points and rivers 416 KB, and between them they
  are what turns a country outline into something you can navigate.

  <b>Province and district boundaries, roads and anything at street scale are a
  different job, and this server is the right tool for it:</b> import that data into
  the datastore, publish it, and point the console's basemap template at your own
  vector tiles. No size limit, no third-party licence, and it exercises the tile
  pipeline this product is built on.

  Names are ranked, so the map shows a dozen at world zoom and hundreds at regional
  zoom instead of 7,342 at once. Declutter does the rest.
*/
const cities = new ol.layer.Vector({
  source: new ol.source.Vector({
    url: `${location.origin}/console/ground-cities.geojson`,
    format: new ol.format.GeoJSON({
      dataProjection: "EPSG:4326",
      featureProjection: WEB_MERCATOR,
    }),
    attributions: "Natural Earth (public domain)",
  }),
  declutter: true,
  style: (feature, resolution) => {
    // A rank threshold that loosens as you zoom in: at world resolution only the
    // most important names, at city resolution most of them.
    const allowed = resolution > 20000 ? 2
      : resolution > 8000 ? 4
        : resolution > 2000 ? 6
          : resolution > 400 ? 8
            : 10;

    if (feature.get("rank") > allowed) {
      return null;
    }

    const capital = feature.get("capital") === 1;

    return new ol.style.Style({
      image: new ol.style.Circle({
        radius: capital ? 3.4 : 2.4,
        fill: new ol.style.Fill({ color: capital ? "#6b7d76" : "#8b9a94" }),
        stroke: new ol.style.Stroke({ color: "rgba(255,255,255,0.9)", width: 1 }),
      }),
      text: new ol.style.Text({
        text: feature.get("name") || "",
        offsetY: -11,
        font: `${capital ? "600 " : ""}11px system-ui, sans-serif`,
        fill: new ol.style.Fill({ color: "#43514c" }),
        stroke: new ol.style.Stroke({ color: "rgba(255,255,255,0.9)", width: 2.5 }),
      }),
    });
  },
});

/*
  <b>Our own vector tiles as extra ground, and this is the answer to "can we use
  OpenStreetMap data".</b> Yes — the data, not their tile service. Those are two
  different things and only the service has a policy that forbids this use.

  The route is: download an extract, import it here, publish it, and the server cuts
  tiles from it. Nothing is redistributed by us, so the ODbL obligations stay with
  whoever imported the data — attribution included, which is why the name is shown.
  There is no size ceiling and no third-party request at runtime.

  Turkey's 81 provincial boundaries went through it in one step: 6.2 MB of GeoJSON
  from Overpass became 5,433 rows, and the tile service answers 118 KB at z6 and
  serves the second request from cache.

  Set it with `?ground=hosted/tr_il`, or persistently in localStorage under
  `gis-ground-tiles`. Names come from whichever attribute the layer has.
*/
const GROUND_KEY = "gis-ground-tiles";

/*
  <b>Several grounds, not one.</b> A basemap of Turkish administrative boundaries is
  districts *and* roads; offering a single choice meant picking which half of the map
  to have. Stored as a list, drawn bottom-up in the order chosen.
*/
function chosenGrounds() {
  /*
    <b>`?ground=` is remembered, and forgetting it was the bug.</b> The parameter
    selected a ground for one page load and wrote nothing down, so opening the same
    viewer without it fell back to the vendored world — which read as "Natural Earth
    is still coming" and was exactly right. A link that chooses a ground has to be a
    way of choosing it, not a way of previewing it once.
  */
  const fromQuery = QUERY.get("ground");

  if (fromQuery !== null) {
    const chosen = fromQuery ? fromQuery.split(",").filter(Boolean) : [];
    localStorage.setItem(GROUND_KEY, JSON.stringify(chosen));
    return chosen;
  }

  try {
    const stored = JSON.parse(localStorage.getItem(GROUND_KEY) || "[]");
    return Array.isArray(stored) ? stored.filter(Boolean) : [stored].filter(Boolean);
  } catch {
    // An older single-value setting, kept working rather than discarded.
    const single = localStorage.getItem(GROUND_KEY);
    return single ? [single] : [];
  }
}

// Neutral and distinguishable, by position rather than by guessing from the name —
// a service called "roads" may hold anything, and styling on a name would be a
// convention nobody agreed to.
const GROUND_PENS = [
  { color: "#8b9aa4", width: 1.0 },
  { color: "#a8968a", width: 1.3 },
  { color: "#94a396", width: 0.8 },
  { color: "#9c93a8", width: 1.1 },
];

/*
  <b>Drawn by geometry, not by name.</b> A ground made only of grey lines is
  unreadable once there is more than one of them: an area has to read as an area, a
  line as a line, a point as a labelled point. Deciding that from the feature's own
  geometry is the one honest signal available — the alternative is matching service
  names, which is a convention nobody agreed to and which breaks the first time
  somebody names a layer differently.

  Labels come from whichever attribute looks like a name. Imported data does not have
  to be told what to call its name column, and the candidates are short and explicit
  rather than a guess at every possible spelling.
*/
const NAME_KEYS = ["ad", "name", "isim", "ilce", "il", "ref"];

function labelOf(feature) {
  for (const key of NAME_KEYS) {
    const value = feature.get(key);
    if (value) return String(value);
  }
  return "";
}

function tileGround(service, index) {
  const pen = GROUND_PENS[index % GROUND_PENS.length];

  const at = `${location.origin}/rest/services/${service.split("/").map(encodeURIComponent).join("/")}/VectorTileServer`;
  const source = new ol.source.VectorTile({
    format: new ol.format.MVT(),
    url: `${at}/tile/{z}/{y}/{x}.pbf`,
    attributions: `${service} — imported data, attribution is the operator's`,
    maxZoom: 22,
  });

  // The service's own credits once its document says them, in place of the generic line (ux review, 2026-10-13).
  fetch(`${at}?f=json`, { headers: { Accept: "application/json" } })
    .then(response => response.json())
    .then(doc => { if (doc && doc.copyrightText) source.setAttributions(escape(doc.copyrightText)); })
    .catch(() => { /* the generic line stands */ });

  return new ol.layer.VectorTile({
    declutter: true,
    source,
    style: (feature, resolution) => {
      const kind = feature.getGeometry().getType();

      if (kind === "Polygon" || kind === "MultiPolygon") {
        // Land, or anything else with an inside. Filled so the sea becomes sea.
        return new ol.style.Style({
          fill: new ol.style.Fill({ color: "#efe9dc" }),
          stroke: new ol.style.Stroke({ color: "#b3a595", width: 0.8 }),
        });
      }

      if (kind === "Point" || kind === "MultiPoint") {
        // Places, with their names, thinned by zoom so a country of towns is not
        // 1,400 labels at once.
        if (resolution > 2000) return null;

        return new ol.style.Style({
          image: new ol.style.Circle({
            radius: 2.6,
            fill: new ol.style.Fill({ color: "#6b7d76" }),
            stroke: new ol.style.Stroke({ color: "rgba(255,255,255,0.9)", width: 1 }),
          }),
          text: new ol.style.Text({
            text: labelOf(feature),
            offsetY: -11,
            font: "11px system-ui, sans-serif",
            fill: new ol.style.Fill({ color: "#43514c" }),
            stroke: new ol.style.Stroke({ color: "rgba(255,255,255,0.9)", width: 2.5 }),
          }),
        });
      }

      return new ol.style.Style({
        stroke: new ol.style.Stroke({ color: pen.color, width: pen.width }),
      });
    },
  });
}

/*
  A rendered raster basemap, if the operator has one they may use.

  <b>This is the honest answer to "I want it to look like openstreetmap.org".</b> That
  screen is a rendered tile service — OSM Carto over a full planet import, with
  landuse, water, road casings and label placement. Boundary lines imported as vector
  data will never resemble it, and saying otherwise wasted several rounds.

  There are three ways to have that look and only one of them is available to this
  product today:

  · **openstreetmap.org's own tiles** — forbidden by their Tile Usage Policy for
    exactly this use, and they answered 403 when it was tried (ADR-020 §4a).
  · **A provider you have an account with** — MapTiler, Stadia, Thunderforest, Carto,
    Esri, Mapbox. Paste the URL with your key here. Nothing is shipped by us, and the
    terms are between you and them, which is why this is a box rather than a default.
  · **Rendering it ourselves** — a full extract, a cartographic style and a renderer.
    v1 has no renderer at all: ADR-004 is `DEFERRED` and v1-scope §3b cut rendering.
    Not a small task and not pending.

  Both template shapes are accepted, because ArcGIS writes one and everybody else
  writes the other, and a paste that silently draws nothing is the worst outcome.
*/
const BASEMAP_KEY = "gis-basemap";

/*
  <b>The rendered OpenStreetMap map, by default, with nothing to choose.</b>

  Their tile servers appeared to refuse us and the diagnosis was wrong in an
  important way: there is no 403. The same tile URL answers 200 twice over — a 6.9 KB
  PNG reading "Access blocked" when the request carries no identification, and the
  real 40 KB map when it carries a Referer. Our own `Referrer-Policy: no-referrer`
  was stripping it. The console now sends `strict-origin-when-cross-origin`, which is
  the origin and nothing else, so the credential that header protects still cannot
  leave.

  <b>Their Tile Usage Policy still says these servers are not for an application's
  default basemap</b>, and that is stated here rather than left out: it is the owner's
  decision, taken after the constraint was put in front of them, and the template
  below is how a deployment points somewhere it is entitled to. Attribution is
  displayed, which the licence does require.
*/
/*
  `OSM_TILES` is ground.js's, and this file used to declare it again.

  <b>That one line stopped this entire viewer from running, and nothing noticed for
  four days.</b> It read `const OSM_TILES = window.OSM_TILES;` — wrong twice at once.
  A top-level `const` in a classic script does not become a property of `window`, so
  the value read `undefined`; and declaring the same name a second time in the shared
  global lexical scope is a `SyntaxError`, which the browser raises while parsing,
  before any line of this file executes. So the page rendered its static header and
  nothing else: no map, no facts, no picker, and no error visible to anybody who was
  not looking at devtools. Every "View in: Map" link on every service page led to it.

  <b>Found on 2026-08-21, by pointing a headless browser at the page</b> while adding
  the MapServer face. Not by a test: the console suite has sixty-nine of them and
  none loads this page. That is the third time a control that exists has been invisible
  in this repository, and the same lesson each time — a green suite is not a loaded
  page.

  <b>Used rather than re-declared now.</b> `guarded with `typeof` because an absent
  ground.js makes the name a `ReferenceError` rather than `undefined`, which is the
  failure this guard was written for and could not previously detect.
*/
const NO_BASEMAP = "none";

if (typeof OSM_TILES === "undefined" || !OSM_TILES) {
  problem("ground.js did not load",
    " — the map has no ground to draw. This page loads it before view.js for the "
    + "one constant that decides which tiles are the ground.");
}

function basemapTemplate() {
  const fromQuery = QUERY.get("basemap");

  if (fromQuery !== null) {
    localStorage.setItem(BASEMAP_KEY, fromQuery || NO_BASEMAP);
    return fromQuery;
  }

  const stored = localStorage.getItem(BASEMAP_KEY);

  // Nothing stored means the default, not "off". Turning it off is a deliberate
  // act and is stored as such, so a default can change later without overriding
  // somebody who said no.
  if (stored === null) return OSM_TILES;
  return stored === NO_BASEMAP ? "" : stored;
}

function asXyz(template) {
  return template
    .replace(/\{level\}/gi, "{z}")
    .replace(/\{col\}/gi, "{x}")
    .replace(/\{row\}/gi, "{y}");
}

const basemapUrl = basemapTemplate();

const basemap = !basemapUrl ? null : new ol.layer.Tile({
  source: new ol.source.XYZ({
    url: asXyz(basemapUrl),
    crossOrigin: "anonymous",
    maxZoom: 19,
    attributions: localStorage.getItem(BASEMAP_KEY + "-credit")
      || (basemapUrl === OSM_TILES
        ? '© <a href="https://www.openstreetmap.org/copyright" target="_blank" '
          + 'rel="noreferrer">OpenStreetMap</a> contributors'
        : "Basemap: whoever you are entitled to use"),
  }),
});

const groundTiles = chosenGrounds();
const ourTiles = groundTiles.map((service, index) => tileGround(service, index));

/*
  <b>Natural Earth is the fallback, not the ground.</b> Asked plainly for OSM instead
  of Natural Earth, and with imported tiles present that is exactly what happens:
  none of the vendored files are drawn at all — no countries, no lakes, no rivers, no
  city list, no graticule.

  It stays in the build for the case it was added for: a server with nothing imported
  yet. A first-run console that draws a blank field is worse than one that draws a
  coarse world, and there is no third option that costs nothing.

  The land silhouette then has to come from the imported data too, which is why the
  Turkey polygon was fetched — a boundary drawn as lines gives no land to fill, and
  lines on an empty field are not a map either.
*/
const HAS_IMPORTED_GROUND = ourTiles.length > 0;

/**
 * Offers the tile services this server has as grounds to draw under the data.
 *
 * <b>This was a query parameter, which is the same as not existing.</b> The whole
 * answer to "can we use OpenStreetMap data" is *import it and serve your own
 * tiles*, and hiding the way to select it behind `?ground=` meant nobody would ever
 * see the answer working. Discovered from the services directory, so anything
 * published here shows up without a list to maintain.
 */
async function drawGroundPicker() {
  const box = $("grounds");
  if (!box || box.dataset.done) return;
  box.dataset.done = "1";

  let services = [];
  for (const folder of ["hosted", ""]) {
    try {
      const directory = await (await fetch(
        `${location.origin}/rest/services${folder ? "/" + folder : ""}?f=json`,
        { headers: { Accept: "application/json" } })).json();

      for (const service of directory.services || []) {
        if (service.type === "VectorTileServer" && service.name !== SERVICE) {
          services.push(service.name);
        }
      }
    } catch { /* a folder we cannot read is not a ground */ }
  }

  services = [...new Set(services)].sort();

  if (!services.length) {
    box.innerHTML = `<span>No tile service to use as a ground. Import one — an OSM extract,
      for instance — publish it, and it appears here.</span>`;
    return;
  }

  /*
    <b>The ground says what it is.</b> Which of two grounds was drawn was decided
    silently from a stored setting, so "Natural Earth is still coming" could not be
    told from "Natural Earth is what you chose". A default nobody can see is a
    default nobody can correct.
  */
  /*
    <b>What is drawn, not what was configured.</b> This said "Natural Earth — the
    vendored fallback" while the rendered OpenStreetMap basemap was on screen and
    Natural Earth was not drawn at all: the line described the *ground* setting and
    ignored the basemap above it. A state line that names the wrong layer is worse
    than none, because it is the thing somebody checks when the map looks wrong.

    Seen in a screenshot on 2026-08-16 — the first one taken of this page, which is
    its own lesson.
  */
  // <b>What is on, is on.</b> The server's ground is drawn here exactly as a ground picked here would be,
  // so its buttons show pressed, and the first click starts from it rather than from nothing — which
  // silently dropped every other layer of the server's ground.
  const drawn = groundTiles.length || hasOwnGround() ? groundTiles : SERVER_GROUND_DRAWN;
  const fromServer = !groundTiles.length && SERVER_GROUND_DRAWN.length > 0;

  const parts = [];
  if (basemapUrl && !(fromServer && basemapUrl === OSM_TILES)) {
    parts.push(basemapUrl === OSM_TILES
      ? "<b>OpenStreetMap</b>'s public map"
      : "<b>your basemap</b>");
  }
  if (groundTiles.length) {
    parts.push(`${groundTiles.length} imported layer${groundTiles.length === 1 ? "" : "s"} (your choice)`);
  } else if (fromServer) {
    parts.push(`the server's ground: ${escape(SERVER_GROUND_DRAWN.map((s, i) => (i ? GraticulaI18n.t(", then {0}", s) : s)).join(""))}`);
  }
  if (!parts.length) {
    parts.push("<b>Natural Earth</b> — the vendored fallback");
  }

  const state = parts.join(" + ");

  box.innerHTML = `<span>Ground</span><span style="font-weight:400">${state}</span>`
    + services.map((name, i) => {
      const on = drawn.includes(name);
      const pen = GROUND_PENS[drawn.indexOf(name) % GROUND_PENS.length];
      return `<button data-ground="${escape(name)}" class="${on ? "on" : ""}" aria-pressed="${on}">`
        + (on ? `<i style="display:inline-block;width:8px;height:2px;vertical-align:2px;`
          + `margin-right:5px;background:${pen.color}"></i>` : "")
        + `${escape(name)}</button>`;
    }).join("")
    + (groundTiles.length
      ? `<button data-ground="" title="Draw only the vendored Natural Earth ground">Clear</button>`
      : "")
    + (hasOwnGround() && SERVER_GROUND.length
      ? `<button data-ground-server="1">Use the server's ground</button>`
      : "");

  box.onclick = event => {
    if (event.target.closest("button[data-ground-server]")) {
      // Back to the operator's ground: forgetting this browser's choice is what "keeps theirs" undoes.
      localStorage.removeItem(GROUND_KEY);
      const url = new URL(location.href);
      url.searchParams.delete("ground");
      location.href = url.toString();
      return;
    }

    const button = event.target.closest("button[data-ground]");
    if (!button) return;

    const name = button.dataset.ground;
    const next = !name
      ? []
      : drawn.includes(name)
        ? drawn.filter(g => g !== name)
        : [...drawn, name];

    localStorage.setItem(GROUND_KEY, JSON.stringify(next));

    // Reloaded rather than swapped live: the grounds sit under the data in a fixed
    // order, and rebuilding that order in place is more code than a reload is worth
    // on a page somebody opened to look at one layer.
    const url = new URL(location.href);
    url.searchParams.delete("ground");
    location.href = url.toString();
  };
}

/*
  <b>A rendered basemap is the ground; everything else is only there when it is not.</b>
  With OpenStreetMap drawn underneath there is nothing for Natural Earth's coastlines
  or its city list to add — they would print a second set of names over the first. Any
  imported layers still draw on top, because boundaries over a rendered map is exactly
  what an operator wants from them.
*/
const ground = basemap
  ? [basemap, ...ourTiles]
  : HAS_IMPORTED_GROUND
    ? ourTiles
    : [
    countries,
    groundLayer("ground-lakes.geojson", new ol.style.Style({
      fill: new ol.style.Fill({ color: WATER }),
      stroke: new ol.style.Stroke({ color: "#8fa7b2", width: 0.5 }),
    })),
    groundLayer("ground-rivers.geojson", new ol.style.Style({
      stroke: new ol.style.Stroke({ color: "#a8c2ce", width: 1 }),
    })),
    groundLayer("ground-graticule.geojson", new ol.style.Style({
      stroke: new ol.style.Stroke({ color: "rgba(120,140,133,0.22)", width: 0.6 }),
    })),
    cities,
  ];

// --------------------------------------------------------------------- the data
//
// <b>Read straight off the FeatureServer with OpenLayers' own EsriJSON format.</b>
// This server produces Esri JSON and refuses `f=geojson` (it answered it as Esri JSON until
// 2026-09-15), and this page did not have to change: the reader exists.

const ESRI = new ol.format.EsriJSON();
const ACCENT = "#b8422e";

/*
  <b>The data is the one thing on this page that should be loud.</b> It was drawn in
  the console's own accent green, at the same value as the land, which made eight
  buildings on a beige continent invisible even when framed. A ground exists to be
  ignored; the layer exists to be seen, so it gets the one saturated colour here and
  the ground keeps none.
*/
const dataStyle = new ol.style.Style({
  fill: new ol.style.Fill({ color: "rgba(184,66,46,0.35)" }),
  stroke: new ol.style.Stroke({ color: ACCENT, width: 2.2 }),
  image: new ol.style.Circle({
    radius: 5.5,
    fill: new ol.style.Fill({ color: ACCENT }),
    stroke: new ol.style.Stroke({ color: "#fff", width: 1.4 }),
  }),
});

const dataSource = new ol.source.Vector();
const dataLayer = new ol.layer.Vector({ source: dataSource, style: dataStyle });

/*
  The map face, drawn server-side and arriving as one image.

  <b>`ratio: 1` rather than OpenLayers' default of 1.5.</b> The default asks for an
  image half again as wide as the viewport so that a small pan needs no new request.
  That is the right trade against a tile cache and the wrong one here: every request
  is a fresh render of real geometry, so a 50% wider image is 50% more work for the
  renderer and for PostGIS, and `MaximumImageWidth` is 4096 — which a 1.5 ratio
  reaches on an ordinary screen and is then refused with a message about a limit the
  user never set.

  <b>Created whether or not it is used.</b> It carries no source until `loadMap`
  builds one, so an unused instance costs nothing and the map's layer order stays the
  same on both faces.
*/
const imageLayer = new ol.layer.Image({ visible: FACE === "MapServer" });

const map = new ol.Map({
  target: "map",
  layers: [...ground, dataLayer, imageLayer],
  view: new ol.View({
    projection: WEB_MERCATOR,
    center: [0, 0],
    zoom: 2,
  }),
  // <b>The wheel zooms whether or not the map has focus</b>, as in Map Viewer: `#map` takes focus for the keyboard
  // since 2026-10-19, and OpenLayers' focus-only default would then ignore the wheel until the map was clicked.
  interactions: ol.interaction.defaults.defaults({ onFocusOnly: false }),
  controls: ol.control.defaults.defaults({ attribution: true }).extend([
    // A scale bar and a readout of where the pointer is. Both are how a map says
    // what it is showing; without them a screen of shapes carries no units.
    //
    // <b>Both render into the status strip rather than into their own corners.</b> A control
    // takes a `target`, so these stay OpenLayers' — a hand-drawn scale bar would be a second
    // answer to *how far is that*, and the two would part company the first time a projection
    // changed. What the strip adds is the sentence between them: which face drew this.
    new ol.control.ScaleLine({ units: "metric", target: $("stripScale") }),
    new ol.control.MousePosition({
      projection: "EPSG:4326",
      className: "ol-mouse-position",
      target: $("stripWhere"),
      // Named, latitude first (UX sweep m4): "44.8737, 32.4437" was longitude first and unlabelled.
      coordinateFormat: coordinate => coordinate
        ? `lat ${coordinate[1].toFixed(4)}, lon ${coordinate[0].toFixed(4)}` : "",
    }),
  ]),
});

/*
  <b>The server's ground, when this browser has not chosen one — Q-110, ADR-086.</b>
  Drawn exactly where a ground picked here would be: over the rendered basemap and
  under the data. Added once the portal has answered rather than waited for, so a
  slow portal delays the ground and not the map.
*/
let SERVER_GROUND_DRAWN = [];

if (QUERY.get("ground") === null && !hasOwnGround()) {
  SERVER_GROUND_READY.then(list => {
    SERVER_GROUND_DRAWN = list;
    list.forEach((service, index) =>
      map.getLayers().insertAt((basemap ? 1 : 0) + index, tileGround(service, index)));

    // <b>Instead of OpenStreetMap, not over it</b> — as the console and the SDK page draw it, and as the
    // Settings card promises. An operator who chose a ground to stop calling openstreetmap.org was still
    // calling it from here; the design review of 2026-09-24 counted 46 requests.
    if (list.length && basemap && basemapUrl === OSM_TILES) basemap.setVisible(false);

    const box = $("grounds");
    if (box?.dataset.done) { delete box.dataset.done; drawGroundPicker(); }
  });
} else {
  // Still read, so the picker can offer a way back to it from a ground of this browser's own.
  SERVER_GROUND_READY.then(() => {
    const box = $("grounds");
    if (SERVER_GROUND.length && box?.dataset.done) { delete box.dataset.done; drawGroundPicker(); }
  });
}

/**
 * The two faces, as links that keep every other parameter.
 *
 * <b>Links rather than buttons, because switching face reloads the page.</b> `FACE` is read once
 * at module scope and decides which layers the map is built with; changing it in place would mean
 * tearing down and rebuilding everything the page has. A link says *this goes somewhere*, which
 * is what happens, and it works with the middle mouse button — which is how somebody compares the
 * two faces side by side, and comparing them is the whole point of the page.
 */
function drawFaces() {
  const box = $("faces");

  if (!box) return;

  const link = (face, label) => {
    const to = new URLSearchParams(QUERY);

    if (face) to.set("face", face); else to.delete("face");

    const here = (face || "") === (QUERY.get("face") || "").toLowerCase();

    return `<a href="?${to}"${here ? ' aria-current="page"' : ""}>${label}</a>`;
  };

  box.innerHTML = link("", "Features") + link("mapserver", "Map image");
}

drawFaces();

/**
 * The legend, from whoever drew the picture.
 *
 * <b>Two faces, two honest answers, and borrowing one for the other is the lie.</b> On
 * `MapServer` this server draws from the layer's stored symbology and can be asked what it
 * painted — a swatch per class, rendered by the same code that rendered the map. On
 * `FeatureServer` the drawing happens here, in one colour declared a few lines above and nothing
 * to do with the layer's document; showing the server's classes over those pixels would describe
 * a picture nobody is looking at, which is exactly what ADR-051 refused a browser-drawn preview
 * for.
 *
 * <b>Quiet when it cannot answer.</b> A legend that failed to load leaves no empty box: the
 * element collapses, and the map is the thing the reader came for.
 *
 * @returns {Promise<void>} when it has drawn or given up.
 */
async function drawLegend() {
  const box = $("legend");

  if (!box) return;

  if (FACE !== "MapServer") {
    // <b>One colour for the whole layer, and saying so is the point.</b> The reader is looking at
    // this viewer's own paint; a swatch without that sentence would be read as the layer's.
    box.innerHTML = `<b>Drawn here</b>
      <span class="row"><span class="swatch" style="background:${ACCENT}"></span>
        <span>${escape($("title")?.textContent || SERVICE || "the layer")}</span></span>
      <span class="said">One color for every feature, chosen in this viewer. The layer's own
        symbology is what the map image face draws.</span>`;

    return;
  }

  try {
    const answer = await fetch(
      `/rest/services/${SERVICE}/MapServer/legend?f=json`,
      { headers: { Accept: "application/json" } });

    if (!answer.ok) { box.innerHTML = ""; return; }

    const said = await answer.json();
    const layers = (said.layers || []).filter(one => one && (one.legend || []).length);

    if (layers.length === 0) { box.innerHTML = ""; return; }

    // <b>Only the layers being drawn.</b> A map service with twelve layers and three switched on
    // has a legend of three; listing all twelve describes a picture that is not on the screen.
    const drawn = layers.filter(one => LAYER === null || String(one.layerId) === String(LAYER));
    const shown = drawn.length ? drawn : layers;

    box.innerHTML = shown.map(one => `<b>${escape(one.layerName || "")}</b>`
      + (one.legend || []).map(entry => `<span class="row">
          <img alt="" src="data:${entry.contentType || "image/png"};base64,${entry.imageData}">
          <span>${escape(entry.label || one.layerName || "")}</span></span>`).join("")).join("");
  } catch {
    // A legend is furniture. Losing it must not cost the map.
    box.innerHTML = "";
  }
}

/**
 * The strip's own two lines: which face drew this, and how far in the view is.
 *
 * <b>Which face is the question this page exists to answer.</b> Having a FeatureServer and a
 * MapServer view of one layer side by side is what found four disagreements by hand on
 * 2026-08-20 — and until the strip, nothing on the screen said which of the two had produced the
 * pixels somebody was looking at. The address in the header names the service; this names the
 * renderer.
 */
function saySource() {
  const where = $("stripMode");

  if (!where) return;

  where.textContent = FACE === "MapServer"
    ? "One picture, drawn by this server from the layer's stored symbology"
    : "Features drawn in this browser, in a style chosen here rather than the layer's";
}

/**
 * The heading: the service's own name, with its folder beneath — the UI sweep of 2026-11-02. The heading used to be
 * `folder/name — layer`, which at 390 px broke mid-word and, with the legend beneath it, said the same path twice.
 */
function showHeading(rest) {
  const parts = SERVICE.split("/");
  const leaf = parts.pop() || SERVICE;
  const folder = parts.join("/");
  // <b>The layer's name only when it adds something — the UI sweep of 2026-11-02, verification round.</b> A layer titled as
  // its service read "name — name". The document's title starts with what the heading says.
  if (rest === ` — ${leaf}`) rest = "";
  $("title").textContent = leaf + rest;
  document.title = `${leaf + rest} · Graticula`;
  const sub = $("titleFolder");
  if (sub) { sub.textContent = folder; sub.hidden = !folder; }
}

/** The zoom, beside the coordinates, because neither is the whole answer alone. */
function sayZoom() {
  const where = $("stripZoom");

  if (!where) return;

  const zoom = map.getView().getZoom();

  where.textContent = Number.isFinite(zoom) ? `z${zoom.toFixed(1)}` : "";
}

saySource();
map.on("moveend", sayZoom);
sayZoom();

/**
 * Fits the view to an extent, once the map has a size to fit it into.
 *
 * <b>This is why the viewer opened on the whole world with its data off screen.</b>
 * `fit` needs the map's pixel size; called before the first render it silently does
 * nothing — no error, no warning, and a header correctly reporting an extent the
 * view is not looking at. Waiting for a size makes the call happen at all.
 */
// Which load the pending fit belongs to. A later load cancels an earlier one's
// pending fit instead of both landing.
let fitFor = 0;

/**
 * Frames an extent once, for one load, and never again on its own.
 *
 * <b>The listener is gone deliberately.</b> This waited for a size by registering a
 * `postrender` handler, and the map re-framed itself whenever it was panned. Reading
 * the code, that listener is `once` and should not have persisted — so rather than
 * argue about which path was firing, the mechanism that could fire is removed:
 * frames are counted, not listened for, and a token makes a stale attempt a no-op.
 * An interaction must never move the view; only a load or the Frame button may.
 */
function fitWhenSized(extent, token = ++fitFor, frames = 0) {
  const go = () => {
    if (token !== fitFor) {
      return;   // a newer load owns the view now
    }

    const size = map.getSize();
    if (!size || !size[0] || !size[1]) {
      // Up to about a second of frames, then give up rather than wait forever.
      if (frames < 60) {
        requestAnimationFrame(() => fitWhenSized(extent, token, frames + 1));
      }
      return;
    }

    /*
      <b>The centre and the resolution, computed here rather than left to `fit`.</b>
      `fit` was called with a correct extent and the view stayed at continental
      zoom — it moved and did not scale, with no error to read. Rather than keep
      guessing at its preconditions, this is the arithmetic it would do: metres per
      pixel is the box divided by the pixels it has to fill, and the larger of the
      two axes wins so nothing is cropped.

      A degenerate box — one point, or a single vertical line — would divide to
      zero, so it is given a floor of one metre per pixel.
    */
    const padding = 48;
    const width = Math.max(extent[2] - extent[0], 0);
    const height = Math.max(extent[3] - extent[1], 0);

    const resolution = Math.max(
      width / Math.max(size[0] - padding * 2, 1),
      height / Math.max(size[1] - padding * 2, 1),
      1);

    const view = map.getView();
    view.setCenter([(extent[0] + extent[2]) / 2, (extent[1] + extent[3]) / 2]);
    view.setResolution(view.getConstrainedResolution(resolution) ?? resolution);

    // <b>Not framed where the layer is not drawn — the UI sweep of 2026-11-02.</b> The whole of a city's buildings is
    // far outside their minimum scale, so the first screen was a basemap under a notice that, at 390 px, sat in a
    // panel nobody had opened. A layer with a limit is framed at the scale it starts drawing at, centred on its extent.
    if (byView && byView.minScale) {
      const limit = byView.minScale * 0.98 / (96 / 0.0254);
      if (view.getResolution() > limit) view.setResolution(view.getConstrainedResolution(limit, 1) ?? limit);
    }
  };

  go();
}

/**
 * Draws the map face: one request, one picture, our renderer.
 *
 * <b>Called once and then reconfigured, not rebuilt.</b> Changing a sublayer's
 * visibility updates the source's `LAYERS` and asks it to redraw, so the view does
 * not move and the ground does not flicker. Rebuilding the source on every click
 * would reset both.
 */
let mapVisible = [];
let mapExtent = null;

function loadMap(document_) {
  const at = `${serviceUrl()}/MapServer/export`;

  const source = new ol.source.ImageArcGISRest({
    url: `${serviceUrl()}/MapServer`,
    ratio: 1,
    params: { LAYERS: `show:${mapVisible.join(",")}`, TRANSPARENT: true },
  });

  /*
    <b>A refused image is silent otherwise.</b> An `ol.source.Image` reports a failed
    load by firing `imageloaderror` and drawing nothing — which looks exactly like a
    layer with no features in it, and is the confusion this whole viewer's fact line
    exists to prevent. The server's refusals say what was wrong, so the fetch is
    repeated once to read the sentence rather than guess at it.
  */
  source.on("imageloaderror", event => {
    const url = (event.image && event.image.getImage && event.image.getImage().src) || at;

    fetch(url, { headers: { Accept: "application/json" } })
      .then(response => response.text())
      .then(text => problem(
        "The map could not be drawn.",
        `<code>${escape(url)}</code><br><br>${escape(text.slice(0, 400))}`))
      .catch(() => problem(
        "The map could not be drawn.",
        `<code>${escape(url)}</code><br><br>No reason came back with the refusal.`));
  });

  imageLayer.setSource(source);

  const box = document_.fullExtent;

  mapExtent = box
    ? ol.proj.transformExtent(
      [box.xmin, box.ymin, box.xmax, box.ymax],
      `EPSG:${(box.spatialReference && (box.spatialReference.latestWkid
        || box.spatialReference.wkid)) || 4326}`,
      WEB_MERCATOR)
    : null;

  const all = (document_.layers || []).filter(l => !/(Group|Network|Parcel) Layer$/.test(l.type || "")).length;

  $("facts").innerHTML =
    `<span><b>${mapVisible.length}</b> of ${all} sublayer${all === 1 ? "" : "s"} `
    + `drawn <b>server-side</b></span>`
    + (mapExtent
      ? `<span><code>${mapExtent.map(v => Math.round(v)).join(", ")}</code></span>`
      : `<span>no extent in the service document</span>`)
    + `<span><code>EPSG:3857</code></span>`
    + (mapExtent ? `<button id="frameLayer">Frame layer</button>` : "")
    + `<a href="${escape(serviceUrl())}/MapServer?f=html">Service document</a>`;

  showHeading(" (MapServer)");

  // <b>Now, not at module scope.</b> The legend names the layer, and at module scope the
  // title is still the markup's placeholder.
  drawLegend();

  /*
    <b>`frameLayer`, the button — not `frame`, which is the page.</b> The button was renamed on
    2026-08-22 because `#frame` is the layout wrapper, and the two lookups were left behind: this
    handler sat on the whole page, so every click anywhere put the layer back in frame. A shift-drag
    ends in a click, so the box zoom was undone before its animation finished, 2026-10-12.
  */
  const frame = $("frameLayer");
  if (frame) frame.onclick = () => fitWhenSized(mapExtent);
  if (mapExtent) fitWhenSized(mapExtent);
  drawGroundPicker();
}

// A page of features, and how many this viewer holds at once. A viewer that will happily fetch a
// million features is a viewer that hangs a browser.
const PAGE = 5000;
const CEILING = 50000;

// The layer being read for the view, or null when the whole layer is in hand.
let byView = null;
let viewController = null;

// What the last finished read covered, and whether it held everything there: a view inside it asks for nothing new.
let lastRead = null;

/** The scale the view is at, as 1:<em>n</em> — 96 pixels to the inch, as ArcGIS reckons it. */
function viewScale() {
  return map.getView().getResolution() * 96 / 0.0254;
}

/**
 * Draws a layer too large to hold by reading only what the view shows.
 *
 * <b>The layer's own visible range is honoured.</b> Zoomed out past its minimum scale nothing is
 * asked for and the strip says how far to come in — what an ArcGIS client does with the same
 * document. Asking anyway would page 50,000 features of a whole city to draw a smear.
 */
function readByView(at, described, count) {
  byView = { at, count, minScale: described.minScale > 0 ? described.minScale : 0 };
  lastRead = null;

  drawLegend();
  drawGroundPicker();

  const box = described.extent;
  const extent = box && Number.isFinite(box.xmin)
    ? ol.proj.transformExtent(
      [box.xmin, box.ymin, box.xmax, box.ymax],
      `EPSG:${(box.spatialReference && (box.spatialReference.latestWkid
        || box.spatialReference.wkid)) || 4326}`,
      WEB_MERCATOR)
    : null;

  byView.extent = extent;

  // The fit's `moveend` reads the view. A layer with no extent moves nothing, so it is read here.
  if (extent) {
    fitWhenSized(extent);
  } else {
    readView();
  }
}

/**
 * The scale notice on the map itself, in a live region — the UI sweep of 2026-11-02. The same sentence is in the facts,
 * which a phone does not show, so a reader at 390 px was looking at a basemap with no explanation.
 */
function sayNotDrawn(text) {
  const note = $("scaleNote");
  if (!note) return;
  note.hidden = !text;
  if (note.textContent !== text) note.textContent = text;
}

/** Reads the features under the view, replacing the last view's. A newer view cancels this one. */
async function readView() {
  if (!byView) return;

  viewController?.abort();
  const controller = viewController = new AbortController();
  const { at, count, minScale, extent } = byView;

  const facts = (said, partial) => {
    $("facts").innerHTML =
      `<span>${said}</span>`
      + `<span>${count.toLocaleString()} in the layer, read for the view</span>`
      + `<span><code>EPSG:3857</code></span>`
      + (extent ? `<button id="frameLayer">Frame layer</button>` : "")
      + `<a href="${escape(at)}?f=html">Layer document</a>`;

    const frame = $("frameLayer");
    if (frame && extent) frame.onclick = () => fitWhenSized(extent);
    return partial;
  };

  if (minScale && viewScale() > minScale) {
    lastRead = null;
    dataSource.clear();
    facts(`Zoom in to 1:${Math.round(minScale).toLocaleString()} to draw it — the layer's visible range`);
    sayNotDrawn(`Not drawn at this scale. Zoom in past 1:${Math.round(minScale).toLocaleString()} to see it.`);
    return;
  }

  sayNotDrawn("");

  const [xmin, ymin, xmax, ymax] = map.getView().calculateExtent(map.getSize());
  const geometry = encodeURIComponent(JSON.stringify(
    { xmin, ymin, xmax, ymax, spatialReference: { wkid: 3857 } }));

  facts("Reading the features in view…");

  const features = [];
  let truncated = false;

  try {
    for (let offset = 0; ;) {
      const query = `${at}/query?where=1%3D1&outFields=*&returnGeometry=true`
        + `&geometry=${geometry}&geometryType=esriGeometryEnvelope&inSR=3857`
        + `&spatialRel=esriSpatialRelIntersects`
        + `&outSR=3857&f=json&resultRecordCount=${PAGE}&resultOffset=${offset}`;

      const response = await fetch(query,
        { headers: { Accept: "application/json" }, signal: controller.signal });
      const payload = await response.json();

      if (!response.ok || payload.error) {
        throw new Error((payload.error && payload.error.message) || `${response.status}`);
      }

      const page = ESRI.readFeatures(payload, { featureProjection: WEB_MERCATOR });
      features.push(...page);
      offset += page.length;

      if (!payload.exceededTransferLimit || page.length === 0) break;

      if (offset >= CEILING) {
        truncated = true;
        break;
      }
    }
  } catch (e) {
    if (controller.signal.aborted) return;
    problem("The layer could not be read.",
      `${escape(e.message || e)}<br><br>Reading <code>${escape(at)}</code> for the view.`);
    return;
  }

  if (controller !== viewController) return;

  lastRead = { extent: [xmin, ymin, xmax, ymax], truncated };
  dataSource.clear();
  dataSource.addFeatures(features);

  facts(`<b>${features.length.toLocaleString()}</b> feature${features.length === 1 ? "" : "s"} in view`
    + (truncated
      ? ` — <b>more exist</b>, stopped at this viewer's ${CEILING.toLocaleString()} ceiling; zoom in`
      : ""));
}

/**
 * <b>A view inside the last complete read asks for nothing.</b> Its features are already drawn — zooming in, or the map
 * shrinking — so a read would fetch them again. Without this the page read in a loop: the facts strip says "Reading the
 * features in view…", which wraps where the count does not, the header grows, the map shrinks by a line, `moveend`
 * fires, and the next read's answer shrinks the header back. Measured 2026-11-07 at 1280 px: about forty queries a
 * second for as long as the page was open (CI run 42374405509 counted 395 in ten seconds).
 */
map.on("moveend", () => {
  if (!byView) return;
  const now = map.getView().calculateExtent(map.getSize());
  if (lastRead && !lastRead.truncated && ol.extent.containsExtent(lastRead.extent, now)
    && !(byView.minScale && viewScale() > byView.minScale)) return;
  readView();
});

/**
 * Loads one layer, replacing whatever was drawn.
 *
 * <b>Everything the server said is reported, including the limit.</b> A viewer
 * that quietly draws the first page of a large layer shows a picture that is
 * wrong in a way nobody can see; `exceededTransferLimit` is the server saying so
 * and it is repeated here rather than dropped.
 */
async function load(layerId, name) {
  dataSource.clear();
  $("attrs").className = "";
  byView = null;
  viewController?.abort();

  const at = `${serviceUrl()}/FeatureServer/${encodeURIComponent(layerId)}`;

  showHeading(name ? ` — ${name}` : ` / ${layerId}`);

  /*
    <b>A layer larger than the ceiling is read for the view, not from its first row, 2026-10-10.</b>
    This read every layer once, from `where=1=1` and offset zero, and stopped at the ceiling. On
    1,270,971 Istanbul buildings that drew the first 50,000 rows of a spatially sorted Parquet file
    — rectangular blocks of the city — and no pan or zoom ever asked again, so wherever the owner
    went the picture was the same. A count decides which of the two reads a layer gets.
  */
  let described;
  let total;

  try {
    [described, total] = await Promise.all([
      fetch(`${at}?f=json`, { headers: { Accept: "application/json" } }).then(r => r.json()),
      fetch(`${at}/query?where=1%3D1&returnCountOnly=true&f=json`,
        { headers: { Accept: "application/json" } }).then(r => r.json()),
    ]);

    // 499 is the same refusal said to a reader with no credential (D-347).
    if (described.error && (described.error.code === 404 || described.error.code === 499)) {
      await refused(404, described.error);
      return;
    }
    if (described.error || total.error) {
      throw new Error((described.error || total.error).message || "refused");
    }
  } catch (e) {
    problem("The layer could not be read.",
      `${escape(e.message || e)}<br><br>Reading <code>${escape(at)}</code>.`);
    return;
  }

  if (Number.isFinite(total.count) && total.count > CEILING) {
    readByView(at, described, total.count);
    return;
  }

  /*
    <b>Paged, because one page of a boundary layer is not a boundary layer.</b> A
    single request returned the server's default page — 1,000 of 25,280 district
    lines — and the header said so honestly while the map showed scattered fragments
    that looked like bad data rather than a partial read. Being told and being shown
    are different things.

    Pages until the server stops saying there is more, up to a ceiling: a viewer that
    will happily fetch a million features is a viewer that hangs a browser. The
    ceiling is reported when it is hit, which keeps the honest half of the old
    behaviour.
  */
  const features = [];
  let truncated = false;
  let offset = 0;

  try {
    for (;;) {
      const query = `${at}/query?where=1%3D1&outFields=*&returnGeometry=true`
        + `&outSR=3857&f=json&resultRecordCount=${PAGE}&resultOffset=${offset}`;

      // Same origin, so the browsing cookie goes with it — the cookie this server
      // sets for GET and HEAD only, which is exactly a viewer's need.
      const response = await fetch(query, { headers: { Accept: "application/json" } });
      const payload = await response.json();

      if (!response.ok || payload.error) {
        throw new Error((payload.error && payload.error.message) || `${response.status}`);
      }

      const page = ESRI.readFeatures(payload, { featureProjection: WEB_MERCATOR });
      features.push(...page);
      offset += page.length;

      if (!payload.exceededTransferLimit || page.length === 0) break;

      if (offset >= CEILING) {
        truncated = true;
        break;
      }
    }
  } catch (e) {
    problem("The layer could not be read.",
      `${escape(e.message || e)}<br><br>Reading <code>${escape(at)}</code> at offset ${offset}.`);
    return;
  }

  dataSource.addFeatures(features);

  const extent = dataSource.getExtent();
  const empty = !features.length || !isFinite(extent[0]);

  $("facts").innerHTML =
    `<span><b>${features.length.toLocaleString()}</b> feature${features.length === 1 ? "" : "s"}`
    + (truncated
      ? ` — <b>more exist</b>, stopped at this viewer's ${CEILING.toLocaleString()} ceiling`
      : "")
    + `</span>`
    + (empty ? "<span>nothing to frame</span>" : `<span><code>${
        extent.map(v => Math.round(v)).join(", ")}</code></span>`)
    + `<span><code>EPSG:3857</code></span>`
    + (empty ? "" : `<button id="frameLayer">Frame layer</button>`)
    + `<a href="${escape(at)}?f=html">Layer document</a>`;

  drawLegend();

  if (empty) {
    problem("Nothing was returned.",
      "The layer answered with no features. It may be empty, or every feature may be "
      + "outside what was asked for.");
    return;
  }

  // The button, not the page — see `loadMap`.
  const frame = $("frameLayer");
  if (frame) frame.onclick = () => fitWhenSized(extent);
  fitWhenSized(extent);
  drawGroundPicker();
}

// ------------------------------------------------------------------ attributes

/**
 * The attributes of the feature at a pixel, in the card; from a click, or from Enter at the map's centre.
 *
 * @param {number[]} pixel where to look.
 * @param {boolean} spoken whether to say the outcome as well, for a reader who asked from the keyboard.
 */
function identifyAt(pixel, spoken) {
  const hit = map.getFeaturesAtPixel(pixel, {
    layerFilter: layer => layer === dataLayer,
    hitTolerance: 4,
  })[0];

  if (!hit) {
    $("attrs").className = "";
    if (spoken) {
      $("said").textContent = FACE === "MapServer"
        ? "The map image is one picture, drawn by this server, so it has no features to read here. Features reads them."
        : "No feature of this layer at the centre of the map.";
    }
    return;
  }

  const properties = hit.getProperties();
  const rows = Object.keys(properties)
    .filter(key => key !== hit.getGeometryName())
    .map(key => `<tr><th translate="no">${escape(key)}</th><td translate="no">${escape(properties[key])}</td></tr>`)
    .join("");

  $("attrs").innerHTML = `<table>${rows || "<tr><td>no attributes</td></tr>"}</table>`;
  $("attrs").className = "on";
  if (spoken) $("said").textContent = "The feature at the centre: its attributes are in the card.";
}

map.on("singleclick", event => identifyAt(event.pixel, false));

// <b>And from the keyboard, as Map Viewer does</b> (UX sweep M7, 2026-10-19): the map takes focus, the arrows pan
// it, and Enter or Space reads what is at its centre. Escape puts the card away.
$("map").addEventListener("keydown", event => {
  if (event.target !== $("map") || (event.key !== "Enter" && event.key !== " ")) return;
  event.preventDefault();
  const centre = map.getView().getCenter();
  if (centre) identifyAt(map.getPixelFromCoordinate(centre), true);
});

document.addEventListener("keydown", event => {
  if (event.key !== "Escape" || $("attrs").className !== "on") return;
  $("attrs").className = "";
  $("map").focus();
});

/** On a phone the grounds and the legend open from two buttons on the map rather than covering a third of it (M4). */
function toggleOnMap(button, box) {
  const open = !box.classList.contains("open");
  box.classList.toggle("open", open);
  button.setAttribute("aria-expanded", String(open));
}

$("groundsOpen").addEventListener("click", () => toggleOnMap($("groundsOpen"), $("grounds")));
$("legendOpen").addEventListener("click", () => toggleOnMap($("legendOpen"), $("legend")));

/**
 * A service this reader cannot open, said as the server and Studio say it, with the two ways on — UX sweep M6.
 *
 * <b>Not-there and not-shared are one answer on purpose</b> (the server's 404 is the same for both, so names cannot be
 * found by guessing), and so is this sentence. A reader who is not signed in is offered Sign in, because a service
 * shared with the organization is one they could open after it.
 */
async function refused(status, error) {
  showHeading("");
  document.title = `${SERVICE} · Graticula`;
  // The service's own page is the same 404, so the way back is the directory (UX sweep round 2, N9).
  $("back").href = "/rest/services";
  $("back").setAttribute("aria-label", "Back to the services directory");
  const directory = `<a href="/rest/services">Services directory</a>`;

  // 499 is the same refusal said to a reader with no credential (D-347): absent and unshared answer it alike.
  if (status !== 404 && error.code !== 404 && error.code !== 499) {
    problem("The service could not be opened.", escape(error.message || String(status)), directory);
    return;
  }

  let signedIn = false;
  try {
    const me = await (await fetch("/rest/whoami", { headers: { Accept: "application/json" } })).json();
    signedIn = !!(me && me.authenticated);
  } catch {
    // Unknown is treated as signed out: offering Sign in to somebody who is costs one click.
  }

  problem(`No service ${SERVICE} that you can open.`,
        // Studio's sign-in takes no address to come back to, so the sentence promises no return (round 2, N9).
    `It may not exist, or it may not be shared with you.${signedIn ? "" : " If it is shared with your organization, it opens once you sign in to Studio."}`,
    (signedIn ? "" : `<a class="primary" href="/studio/">Sign in</a>`) + directory);
}

// ------------------------------------------------------------------------ boot

(async function start() {
  if (!SERVICE) {
    problem("No service named.",
      "This viewer is addressed as <code>?service=hosted/name&amp;layer=0</code>. The services "
      + "directory links here with both.");
    return;
  }

  $("directory").href = `/rest/services/${SERVICE.split("/")[0] || ""}`;
  // The way back is the service's own page, which is where the directory's "View in" link came from.
  $("back").href = `/rest/services/${SERVICE.split("/").map(encodeURIComponent).join("/")}/${FACE}`;
  $("back").setAttribute("aria-label", `Back to ${SERVICE} in the services directory`);

  // Named layer: draw it. Unnamed: the service's layers become a picker, because
  // "view the service" means choosing, not stacking.
  // <b>Except on the MapServer face, 2026-09-30.</b> A named layer returned here whatever the face, so
  // *Map image* with `?layer=0` drew the Features face in this page's own red while the strip said *one
  // picture, drawn by this server* and the legend showed the layer's classes — the picture and its
  // caption disagreeing on the page that exists to say which face drew what. A map image of one layer
  // is the same drawing with only that layer shown.
  if (LAYER !== null && FACE !== "MapServer") {
    await load(LAYER, null);
    return;
  }

  let document_;
  let status = 0;
  try {
    const response = await fetch(`${serviceUrl()}/${FACE}?f=json`,
      { headers: { Accept: "application/json" } });
    status = response.status;
    document_ = await response.json();
  } catch (e) {
    problem("The service document could not be read.", escape(e.message || e));
    return;
  }

  // <b>A service that is not there, or not shared, is said as the server says it</b> — UX sweep M6. This read the
  // refusal's empty layer list and answered "Nothing to draw. This service lists no feature layers.": the wrong cause,
  // and no way on.
  if (document_ && document_.error) {
    await refused(status, document_.error);
    return;
  }

  const drawable = (document_.layers || []).filter(l => !/(Group|Network|Parcel) Layer$/.test(l.type || ""));

  if (!drawable.length) {
    problem("Nothing to draw.", FACE === "MapServer"
      ? "This map service lists no layers."
      : "This service lists no feature layers.");
    return;
  }

  /*
    <b>The picker means opposite things on the two faces.</b> On FeatureServer a
    service's layers are alternatives to look at, so choosing one puts the others
    away. On MapServer they are a composition — fusing them into one drawing is what
    a map service is for — so the picker toggles and several stay on. Both are one
    click, and neither stacks unrelated geometry, which is what this page did before
    D-45.
  */
  const fused = FACE === "MapServer";

  const only = LAYER !== null ? String(LAYER) : null;

  $("picker").innerHTML = drawable.map((l, i) =>
    `<button data-id="${l.id}"${(fused && (only === null || String(l.id) === only)) || (!fused && i === 0)
      ? ' class="on"' : ""} translate="no">${escape(l.name)}</button>`).join("");

  $("picker").onclick = event => {
    const id = event.target.dataset && event.target.dataset.id;
    if (!id) return;

    if (fused) {
      const on = !event.target.classList.contains("on");
      event.target.classList.toggle("on", on);

      mapVisible = [...$("picker").querySelectorAll("button.on")]
        .map(button => button.dataset.id);

      // <b>`show:` with nothing after it is not "draw nothing" to every server, and
      // guessing which is which is not this viewer's job.</b> The layer is hidden
      // instead, which is unambiguous and asks for no image at all.
      imageLayer.setVisible(mapVisible.length > 0);

      if (mapVisible.length > 0) {
        imageLayer.getSource().updateParams({ LAYERS: `show:${mapVisible.join(",")}` });
      }

      const count = $("facts").querySelector("b");
      if (count) count.textContent = String(mapVisible.length);
      return;
    }

    for (const button of $("picker").querySelectorAll("button")) {
      button.classList.toggle("on", button === event.target);
    }
    load(id, event.target.textContent);
  };

  if (fused) {
    dataLayer.setVisible(false);
    mapVisible = only !== null && drawable.some(l => String(l.id) === only)
      ? [only]
      : drawable.map(l => String(l.id));
    loadMap(document_);
    return;
  }

  await load(drawable[0].id, drawable[0].name);
})();
