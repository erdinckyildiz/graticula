/*
  Vector tiles drawn by their style — D-605, 2026-12-11. Moved out of webmap.js, where the map viewer drew a
  `VectorTileLayer` basemap and a vector tile operational layer with them, so that a dashboard's map (dashboard.js) draws a
  web map's vector-tile basemap as the viewer does rather than as OpenStreetMap, as esri-symbols.js was moved for D-502.
  What it reads of the style specification is unchanged; the history of each part is kept with it below.

  - `glStyle(ol, style)` — an OpenLayers style function for a style document's fill, line and circle layers;
  - `glFilter`, `glEval`, `glValue`, `glColour`, `glBetween` — the parts of it, testable in Node;
  - `serviceOf(entry, origin)` — a `VectorTileLayer` entry's VectorTileServer address;
  - `basemapLayers(ol, baseMapLayers, { fetchJson, plainStyle, origin, onLayer })` — an OpenLayers VectorTile layer for each
    visible-or-not `VectorTileLayer` entry of a basemap, in plain grey until its style has been read, then in its style.

  One global, GraticulaVectorTiles, because Studio's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  const defaultOl = () => root.ol;

  /**
   * Draws vector tiles the way the service's own style says — the style ArcGIS Pro and the ArcGIS Maps SDK
   * read from `resources/styles/root.json`.
   *
   * <b>2026-09-30, from the design review.</b> A vector tile layer on a web map was drawn in one flat
   * palette colour: this viewer never read the style, so a layer classified orange and blue on its item
   * page was blue here, and the same service looked different in the two places a publisher checks it.
   *
   * <b>The part of the style language this server writes, and nothing more.</b> `VectorTileServerMetadataWriter`
   * emits fill, line and circle layers, each with a `source-layer`, legacy filters (`==`, `!=`, `in`,
   * `!in`, `all`, `any`, comparisons) and paint values that are constants, `stops`, or the expressions
   * `glEval` reads. Symbol layers — labels and icons — are not drawn here, and a filter this does not understand
   * lets the feature through rather than hiding it, so the failure is *drawn without its class* rather
   * than *missing*. A full interpreter is ADR territory (the design review proposed MapLibre); this is
   * the repair that makes today's viewer honest.
   */
  function glFilter(filter, feature) {
    if (!Array.isArray(filter) || filter.length === 0) return true;

    const [op, ...args] = filter;
    const value = key => key === "$type"
      ? ({ Point: "Point", MultiPoint: "Point", LineString: "LineString", MultiLineString: "LineString",
           Polygon: "Polygon", MultiPolygon: "Polygon" })[feature.getType ? feature.getType() : ""]
      : feature.get(key);

    switch (op) {
      case "all": return args.every(f => glFilter(f, feature));
      case "any": return args.some(f => glFilter(f, feature));
      case "none": return !args.some(f => glFilter(f, feature));
      case "has": return value(args[0]) !== undefined;
      case "!has": return value(args[0]) === undefined;
      // eslint-disable-next-line eqeqeq
      case "==": return value(args[0]) == args[1];
      // eslint-disable-next-line eqeqeq
      case "!=": return value(args[0]) != args[1];
      case "in": { const v = value(args[0]); return args.slice(1).some(x => x == v); } // eslint-disable-line eqeqeq
      case "!in": { const v = value(args[0]); return !args.slice(1).some(x => x == v); } // eslint-disable-line eqeqeq
      case "<": return value(args[0]) < args[1];
      case "<=": return value(args[0]) <= args[1];
      case ">": return value(args[0]) > args[1];
      case ">=": return value(args[0]) >= args[1];
      default: return true;
    }
  }

  /**
   * A style expression's value for one feature at a zoom.
   *
   * <b>2026-10-15, from the owner's screenshot of the showcase.</b> A renderer of many classes is written
   * as one `match` — over a field, or over two or three joined with `concat` and `to-string` (ADR-052
   * §3.17) — and a graduated one as `step` or `interpolate`. This viewer read only constants and `stops`,
   * so every such value fell to its default, black: the ground's districts and places were drawn black
   * where the Maps SDK drew them in their classes. The operators are the ones this server writes, read
   * as the style specification defines them: `match` compares strictly, and `to-string` of nothing is "".
   */
  function glEval(expr, feature, zoom, ol = defaultOl()) {
    // A constant array — a dash pattern — is a value, not an expression.
    if (!Array.isArray(expr) || typeof expr[0] !== "string") return expr;

    const [op, ...args] = expr;
    const ev = e => glEval(e, feature, zoom, ol);
    const text = v => v === null || v === undefined ? "" : typeof v === "object" ? JSON.stringify(v) : String(v);

    switch (op) {
      case "literal": return args[0];
      case "zoom": return zoom;
      case "get": { const v = feature ? feature.get(ev(args[0])) : undefined; return v === undefined ? null : v; }
      case "has": return feature ? feature.get(ev(args[0])) !== undefined : false;
      case "to-string": return text(ev(args[0]));
      case "to-number": {
        for (const a of args) { const n = Number(ev(a)); if (Number.isFinite(n)) return n; }
        return 0;
      }
      case "concat": return args.map(a => text(ev(a))).join("");
      case "coalesce": {
        for (const a of args) { const v = ev(a); if (v !== null && v !== undefined) return v; }
        return null;
      }
      case "case": {
        for (let i = 0; i + 1 < args.length; i += 2) if (ev(args[i])) return ev(args[i + 1]);
        return ev(args[args.length - 1]);
      }
      case "match": {
        const input = ev(args[0]);
        for (let i = 1; i + 1 < args.length; i += 2) {
          const labels = Array.isArray(args[i]) ? args[i] : [args[i]];
          if (labels.some(l => l === input)) return ev(args[i + 1]);
        }
        return ev(args[args.length - 1]);
      }
      case "step": {
        const input = ev(args[0]);
        let chosen = ev(args[1]);
        for (let i = 2; i + 1 < args.length; i += 2) {
          if (typeof input === "number" && input >= args[i]) chosen = ev(args[i + 1]);
          else break;
        }
        return chosen;
      }
      case "interpolate": {
        const [how, inputExpr, ...stops] = args;
        const input = ev(inputExpr);
        if (stops.length < 2) return null;
        if (typeof input !== "number" || input <= stops[0]) return ev(stops[1]);
        for (let i = 2; i + 1 < stops.length; i += 2) {
          if (input > stops[i]) continue;
          const [x0, x1] = [stops[i - 2], stops[i]];
          const base = Array.isArray(how) && how[0] === "exponential" ? Number(how[1]) || 1 : 1;
          const t = base === 1 ? (input - x0) / (x1 - x0) : (base ** (input - x0) - 1) / (base ** (x1 - x0) - 1);
          return glBetween(ev(stops[i - 1]), ev(stops[i + 1]), t, ol);
        }
        return ev(stops[stops.length - 1]);
      }
      case "==": return ev(args[0]) === ev(args[1]);
      case "!=": return ev(args[0]) !== ev(args[1]);
      case "<": return ev(args[0]) < ev(args[1]);
      case "<=": return ev(args[0]) <= ev(args[1]);
      case ">": return ev(args[0]) > ev(args[1]);
      case ">=": return ev(args[0]) >= ev(args[1]);
      case "!": return !ev(args[0]);
      case "all": return args.every(a => ev(a));
      case "any": return args.some(a => ev(a));
      default: return null;
    }
  }

  /** A number or a colour a fraction of the way from one to another. */
  function glBetween(from, to, t, ol = defaultOl()) {
    if (typeof from === "number" && typeof to === "number") return from + (to - from) * t;
    try {
      const [a, b] = [ol.color.asArray(from), ol.color.asArray(to)];
      return a.map((v, i) => i < 3 ? Math.round(v + (b[i] - v) * t) : v + (b[i] - v) * t);
    } catch {
      return t < 0.5 ? from : to;
    }
  }

  /** A paint value for a feature at a zoom: a constant, an expression, or the last `stops` entry at or below the zoom. */
  function glValue(value, zoom, fallback, feature, ol = defaultOl()) {
    if (value === undefined || value === null) return fallback;
    if (Array.isArray(value)) {
      const v = glEval(value, feature, zoom, ol);
      return v === null || v === undefined ? fallback : v;
    }
    if (typeof value !== "object") return value;
    const stops = Array.isArray(value.stops) ? value.stops : [];
    let chosen = stops.length ? stops[0][1] : fallback;
    for (const [z, v] of stops) if (zoom >= z) chosen = v;
    return chosen;
  }

  /** A colour with an opacity folded in. */
  function glColour(colour, opacity, ol = defaultOl()) {
    try {
      const [r, g, b, a] = ol.color.asArray(colour || "#000");
      return [r, g, b, (a ?? 1) * (Number.isFinite(opacity) ? opacity : 1)];
    } catch {
      return [0, 0, 0, Number.isFinite(opacity) ? opacity : 1];
    }
  }

  /** An OpenLayers style function for a style document's fill, line and circle layers. */
  function glStyle(ol, style) {
    const layers = (style.layers || []).filter(l => ["fill", "line", "circle"].includes(l.type));
    const cache = new Map();

    return (feature, resolution) => {
      const zoom = Math.log2(156543.03392804097 / resolution);
      const sourceLayer = feature.get("layer");
      const out = [];

      for (const l of layers) {
        if (l["source-layer"] && l["source-layer"] !== sourceLayer) continue;
        if (Number.isFinite(l.minzoom) && zoom < l.minzoom) continue;
        if (Number.isFinite(l.maxzoom) && zoom >= l.maxzoom) continue;
        if (!glFilter(l.filter, feature)) continue;

        // <b>Read for this feature, and cached by what was read</b>: a `match` gives each class its own
        // colour, so a style per layer and zoom drew every feature in the first one's.
        const paint = l.paint || {};
        const read = (name, fallback) => glValue(paint[name], zoom, fallback, feature, ol);
        const v = l.type === "fill"
          ? [read("fill-color", "#000"), read("fill-opacity", 1), read("fill-outline-color", null)]
          : l.type === "line"
            ? [read("line-color", "#000"), read("line-opacity", 1), read("line-width", 1), read("line-dasharray", null)]
            : [read("circle-color", "#000"), read("circle-opacity", 1), read("circle-radius", 5),
              read("circle-stroke-width", 0), read("circle-stroke-color", "#fff")];
        const key = `${l.id}|${JSON.stringify(v)}`;
        let drawn = cache.get(key);

        if (!drawn) {
          if (l.type === "fill") {
            const [colour, opacity, outline] = v;
            drawn = new ol.style.Style({
              fill: new ol.style.Fill({ color: glColour(colour, opacity, ol) }),
              stroke: outline ? new ol.style.Stroke({ color: glColour(outline, opacity, ol), width: 1 }) : undefined,
            });
          } else if (l.type === "line") {
            const [colour, opacity, width, dash] = v;
            drawn = new ol.style.Style({
              stroke: new ol.style.Stroke({
                color: glColour(colour, opacity, ol),
                width,
                lineDash: Array.isArray(dash) ? dash.map(d => d * width) : undefined,
              }),
            });
          } else {
            const [colour, opacity, radius, edge, edgeColour] = v;
            drawn = new ol.style.Style({
              image: new ol.style.Circle({
                radius,
                fill: new ol.style.Fill({ color: glColour(colour, opacity, ol) }),
                stroke: edge > 0 ? new ol.style.Stroke({ color: glColour(edgeColour, opacity, ol), width: edge }) : undefined,
              }),
            });
          }

          // A zoom-driven width is a new key at every frame of a zoom; the cache is a cache, not a record.
          if (cache.size > 4096) cache.clear();
          cache.set(key, drawn);
        }

        out.push(drawn);
      }

      return out;
    };
  }

  /** A vector tile basemap layer's service address: from its style's address, else from its id on this server. */
  function serviceOf(entry, origin) {
    return entry.styleUrl && entry.styleUrl.includes("/VectorTileServer")
      ? entry.styleUrl.slice(0, entry.styleUrl.indexOf("/VectorTileServer") + "/VectorTileServer".length)
      : entry.url && /\/VectorTileServer\/?$/i.test(entry.url) ? entry.url.replace(/\/$/, "")
        : `${origin}/rest/services/${entry.id}/VectorTileServer`;
  }

  /**
   * The basemap's vector tile layers, bottom first, each `{ entry, layer, service, styleUrl, style }` where `style` is the
   * promise of its style document. Past `maxZoom` the last tiles are drawn larger (an area kept on a phone has no closer ones). `fetchJson(url)` reads it (the page's own fetch, with its token); `plainStyle` draws
   * the tiles until it arrives and for good when it cannot be read; `onLayer(held, styleDoc | null, error)` is told.
   */
  function basemapLayers(ol, baseMapLayers, { fetchJson, plainStyle, origin = (root.location || {}).origin || "", onLayer = null, fetchTile = null, maxZoom = 22 } = {}) {
    return (baseMapLayers || []).filter(l => l && l.layerType === "VectorTileLayer").map(entry => {
      const service = serviceOf(entry, origin);
      const layer = new ol.layer.VectorTile({
        declutter: true,
        visible: entry.visibility !== false,
        opacity: Number.isFinite(entry.opacity) ? entry.opacity : 1,
        source: new ol.source.VectorTile({ format: new ol.format.MVT(), url: `${service}/tile/{z}/{y}/{x}.pbf`, maxZoom }),
        style: plainStyle,
      });
      // `fetchTile(url)` answers a tile's bytes: how a page signed in by token reads a private service, whose tiles the
      // browser's own request is refused.
      if (fetchTile) layer.getSource().setTileLoadFunction((tile, url) => tile.setLoader((extent, resolution, projection) => {
        fetchTile(url).then(bytes => tile.setFeatures(tile.getFormat().readFeatures(bytes, { extent, featureProjection: projection })), () => tile.setState(3));
      }));
      const styleUrl = entry.styleUrl || `${service}/resources/styles/root.json`;
      const held = { entry, layer, service, styleUrl };
      held.style = Promise.resolve().then(() => fetchJson(styleUrl)).then(style => {
        if (style && Array.isArray(style.layers)) layer.setStyle(glStyle(ol, style));
        if (onLayer) onLayer(held, style, null);
        return style;
      }, error => {
        if (onLayer) onLayer(held, null, error);
        throw error;
      });
      held.style.catch(() => {});
      return held;
    });
  }

  const api = { glFilter, glEval, glBetween, glValue, glColour, glStyle, serviceOf, basemapLayers };

  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaVectorTiles = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
