/*
  graticula.js — Graticula's own map API, ADR-366 (2026-12-25).

  Esri's terms do not allow the ArcGIS Maps SDK for JavaScript in a product that competes with Esri's and is not used
  with an Esri product (E300 footnotes 63 and 64; Master Agreement B.1(i); quoted in ADR-366 §4). So no product page
  loads it. This file reads what ArcGIS documents mean — a layer's renderer, its labels, its popup, a feature query,
  a vector tile style — and draws them with OpenLayers. Scenes are graticula-scene.js, on CesiumJS.

  <b>Our API, the engine behind it.</b> Callers pass `ol` in (Studio's classic scripts share one namespace, and the
  logic that does not draw stays testable in Node), but what they get back is ours: `Graticula.MapView` and the layer
  handles it returns. A page that needs the OpenLayers object for something this API does not offer yet reads
  `view.engine` and says so where it does; each such use is a gap here, not a licence.

  <b>Built on what Studio already shares</b>, not beside it: esri-symbols.js (D-502) turns symbols into styles,
  vector-tiles.js (D-605) reads a tile style, ground.js decides the ground. Load those first.

  Parts:
  - `rendererStyle(ol, info, colour)` — a layer document's renderer as a style (simple, size by value, unique value,
    class breaks, heat map named); moved here from webmap.js, which calls it.
  - `swatches(info, colour)` — the colours a legend shows for the same renderer.
  - `labelOf(labelingInfo)`, `labelStyle(ol, label)`, `scaleRange({ minScale, maxScale })`.
  - `featureSource(ol, options)` — a vector source that asks a FeatureServer layer for what is in view.
  - `vectorTileLayer(ol, options)`, `imageLayer(ol, options)`, `groundLayers(ol, options)`.
  - `MapView` — a map in a container: ground, layers from a service address, a popup that is keyboard-reachable, scale.
*/
(function (root) {
  "use strict";

  const G = root.Graticula = root.Graticula || {};
  const SYM = () => root.GraticulaEsriSymbols;
  const VT = () => root.GraticulaVectorTiles;

  // ----------------------------------------------------------------------------- small parts

  function escape(value) {
    return String(value ?? "").replace(/[&<>"']/g,
      c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  }

  /** An Esri colour array as #rrggbb, or `fallback`. */
  function hex(rgba, fallback) {
    if (!Array.isArray(rgba) || rgba.length < 3) return fallback;
    return "#" + rgba.slice(0, 3).map(v => Math.max(0, Math.min(255, Number(v) || 0)).toString(16).padStart(2, "0")).join("");
  }

  /** Web Mercator metres per scale unit at 96 dpi, as ArcGIS converts them. */
  const PER_SCALE = 1 / (96 * 39.37);

  /**
   * ArcGIS's `minScale` (most zoomed out it draws at) and `maxScale` (most zoomed in), zero meaning no limit, as
   * OpenLayers resolutions. OpenLayers leaves a layer out *at* its maxResolution and ArcGIS draws it at its minScale, so
   * `slack` widens the bound by a hair: the wheel stops on whole zooms, and 1:72,224 is exactly zoom 13.
   */
  function scaleRange(range, slack = 1) {
    const min = Number(range && range.minScale) || 0;
    const max = Number(range && range.maxScale) || 0;
    return {
      ...(min > 0 ? { maxResolution: min * PER_SCALE * slack } : {}),
      ...(max > 0 ? { minResolution: max * PER_SCALE / slack } : {}),
    };
  }

  /** A map resolution as an ArcGIS scale denominator. */
  const scaleOf = resolution => resolution / PER_SCALE;

  // ----------------------------------------------------------------------------- renderers

  /**
   * A style function from a layer document's renderer — simple, unique value and class breaks, which is what this
   * server publishes (ADR-033), a size that follows a number (ADR-121), and a heat map, which is named and left to the
   * caller to draw as its own kind of layer. Anything else draws in one colour and says so with `plain`.
   *
   * @returns {{ style, fields: string[], own: boolean, plain?: boolean, heat?: object }}
   */
  function rendererStyle(ol, info, colour) {
    const plain = SYM().plainStyle(ol, colour);
    const renderer = SYM().whole(info && info.drawingInfo && info.drawingInfo.renderer);

    if (!renderer) return { style: plain, fields: [], own: false, plain: true };

    const sizeInfo = (renderer.visualVariables || []).find(v => v && v.type === "sizeInfo" && v.field);
    if (renderer.type === "simple" && sizeInfo) {
      const sized = new Map();
      const lo = Number(sizeInfo.minDataValue);
      const hi = Number(sizeInfo.maxDataValue);
      return {
        style: feature => {
          const value = Number(feature.get(sizeInfo.field));
          if (!Number.isFinite(value)) return null;
          const t = hi > lo ? Math.max(0, Math.min(1, (value - lo) / (hi - lo))) : 0;
          const pt = Math.round(Number(sizeInfo.minSize) + t * (Number(sizeInfo.maxSize) - Number(sizeInfo.minSize)));
          if (!sized.has(pt)) {
            const cim = root.GraticulaCim && root.GraticulaCim.isCim(renderer.symbol);
            const symbol = cim ? root.GraticulaCim.resize(renderer.symbol, pt) : { ...renderer.symbol, size: pt };
            if (Array.isArray(symbol.color)) symbol.color = [...symbol.color.slice(0, 3), 204];
            const style = SYM().symbolStyle(ol, symbol, colour) || plain;
            if (Array.isArray(style)) for (const one of style) one.setZIndex(Number(sizeInfo.maxSize) - pt);
            // The large draw first and the small over them, so no small value is hidden under a large one.
            if (style.setZIndex) style.setZIndex(Number(sizeInfo.maxSize) - pt);
            sized.set(pt, style);
          }
          return sized.get(pt);
        },
        fields: [sizeInfo.field],
        own: true,
      };
    }

    if (renderer.type === "simple") {
      const drawn = SYM().symbolStyle(ol, renderer.symbol, colour, !!(renderer.symbolLayerDrawing && renderer.symbolLayerDrawing.useSymbolLayerDrawing));
      return { style: drawn || plain, fields: [], own: true, plain: !drawn };
    }

    if (renderer.type === "heatmap") {
      return { style: plain, fields: renderer.field ? [renderer.field] : [], own: true, heat: renderer };
    }

    const classes = SYM().classStyle(ol, renderer, colour);
    if (classes) return { style: classes.style, fields: classes.fields, own: true };

    return { style: plain, fields: [], own: false, plain: true };
  }

  /** The colour a symbol reads as in a legend: its fill, or its line where the fill is empty. */
  function symbolColour(symbol) {
    if (!symbol) return null;
    if (root.GraticulaCim && root.GraticulaCim.isCim(symbol)) {
      const known = root.GraticulaCim.colourOf(symbol);
      return known ? `rgba(${known[0]}, ${known[1]}, ${known[2]}, ${known[3]})` : null;
    }
    const opaque = c => Array.isArray(c) && (c.length < 4 || c[3] > 0);
    const css = c => SYM().colour(c, null);
    if (symbol.type === "esriSFS") {
      if (opaque(symbol.color)) return css(symbol.color);
      return symbol.outline && opaque(symbol.outline.color) ? css(symbol.outline.color) : null;
    }
    return opaque(symbol.color) ? css(symbol.color) : null;
  }

  /**
   * The colours a layer's legend swatch shows, from the same renderer the drawing comes from — so the swatch beside a
   * title and the features on the map cannot disagree. Up to four; `colour` where there is no renderer this reads.
   * `heatStops` are the heat map's own colours, which the caller owns.
   */
  function swatches(info, colour, heatStops) {
    const renderer = SYM().whole(info && info.drawingInfo && info.drawingInfo.renderer);
    if (!renderer) return [colour];
    if (renderer.type === "heatmap" && Array.isArray(heatStops)) return heatStops;
    const symbols = renderer.type === "simple" ? [renderer.symbol]
      : renderer.type === "uniqueValue" ? (renderer.uniqueValueInfos || []).map(e => e.symbol)
        : renderer.type === "classBreaks" ? (renderer.classBreakInfos || []).map(e => e.symbol)
          : [];
    const colours = [...new Set(symbols.map(symbolColour).filter(Boolean))].slice(0, 4);
    return colours.length ? colours : [colour];
  }

  // ----------------------------------------------------------------------------- labels

  /**
   * The label a `labelingInfo` asks for — the field, the size and the colours — or null when it shows none. Only a
   * label that is one field's value is read: `$feature["name"]`, `$feature.name` or the older `[name]`; anything else is
   * an expression this does not run, and the layer draws without one.
   */
  function labelOf(labelingInfo) {
    const one = Array.isArray(labelingInfo) ? labelingInfo[0] : null;
    if (!one) return null;
    const text = (one.labelExpressionInfo && one.labelExpressionInfo.expression) || one.labelExpression || "";
    const m = /^\s*\$feature\[\s*["']([^"']+)["']\s*\]\s*$/.exec(text) || /^\s*\$feature\.([A-Za-z_][\w]*)\s*$/.exec(text)
      || /^\s*\[([^\]]+)\]\s*$/.exec(text);
    if (!m) return null;
    const given = one.symbol || {}, text3d = (given.symbolLayers || [])[0];
    // A scene's label symbol keeps its text in a symbol layer: its size in points, its colour in a material.
    const symbol = !text3d ? given : { color: (text3d.material || {}).color, font: { size: text3d.size || (text3d.font || {}).size }, haloSize: (text3d.halo || {}).size, haloColor: (text3d.halo || {}).color };
    const css = (c, fallback) => (Array.isArray(c) ? SYM().colour(c, fallback) : fallback);
    return {
      minScale: Number(one.minScale) || 0,
      maxScale: Number(one.maxScale) || 0,
      field: m[1],
      // Which side of a point it stands on: esriServerPointLabelPlacementAboveRight, …CenterLeft, …BelowCenter.
      place: String(one.labelPlacement || ""),
      bold: ((symbol.font || {}).weight) === "bold",
      size: Number((symbol.font || {}).size) || 10,
      colour: css(symbol.color, "#1f2933"),
      // A scene's label: how it is seen behind what stands before it (web scene `occludedVisibility`, ADR-375).
      behind: ((text3d || {}).occludedVisibility || {}).mode || null,
      halo: Number(symbol.haloSize) > 0 ? css(symbol.haloColor, "#ffffff") : null,
    };
  }

  /** A style function drawing `label` beside each feature. */
  function labelStyle(ol, label) {
    const font = `${label.bold ? "bold " : ""}${Math.round(label.size * 1.33)}px sans-serif`;
    const across = /Left$/.test(label.place) ? -1 : /Right$/.test(label.place) ? 1 : 0;
    const down = /Below/.test(label.place) ? 1 : /Point.*PlacementCenter/.test(label.place) ? 0 : -1;
    return feature => {
      const value = feature.get(label.field);
      if (value === null || value === undefined || value === "") return null;
      const type = (feature.getGeometry() && feature.getGeometry().getType()) || "";
      return new ol.style.Style({
        text: new ol.style.Text({
          text: String(value),
          font,
          fill: new ol.style.Fill({ color: label.colour }),
          stroke: label.halo ? new ol.style.Stroke({ color: label.halo, width: 3 }) : undefined,
          ...(/Point/.test(type) ? { offsetX: (down ? 8 : 12) * across, offsetY: 12 * down,
            textAlign: across < 0 ? "right" : across > 0 ? "left" : "center" } : {}),
          placement: /LineString/.test(type) ? "line" : "point",
          overflow: false,
        }),
      });
    };
  }

  // ----------------------------------------------------------------------------- reading from a server

  /** Query parameters, leaving out what is empty. */
  function params(values) {
    const out = new URLSearchParams();
    for (const [key, value] of Object.entries(values)) {
      if (value !== undefined && value !== null && value !== "") out.set(key, String(value));
    }
    return out.toString();
  }

  const WORLD = [-20037508.342789244, -20037508.342789244, 20037508.342789244, 20037508.342789244];

  /** A view's box clipped to the world, so a map turned past the date line asks for a box the server accepts. */
  const queryBox = extent => [
    Math.max(extent[0], WORLD[0]), Math.max(extent[1], WORLD[1]),
    Math.min(extent[2], WORLD[2]), Math.min(extent[3], WORLD[3]),
  ];

  /**
   * A JSON reader with the ArcGIS error envelope turned into a thrown error carrying `status`. `fetchFn(url, init)` is
   * the page's own, which adds its credentials to its own origin and none to another's.
   */
  function jsonReader(fetchFn) {
    return async url => {
      const response = await fetchFn(url, { headers: { Accept: "application/json" } });
      const text = await response.text();
      let body = null;
      try { body = text ? JSON.parse(text) : null; } catch { /* not JSON */ }
      const envelope = body && typeof body === "object" && body.error;
      if (!response.ok || envelope) {
        const failure = new Error((envelope && envelope.message) || `${response.status} ${response.statusText || ""}`.trim());
        failure.status = (envelope && Number(envelope.code)) || response.status;
        throw failure;
      }
      return body;
    };
  }

  /**
   * A vector source that asks a FeatureServer layer for what is in view, up to `limit`, and keeps what earlier views
   * drew up to `keep`, the farthest from the view going first — as webmap.js did before this was shared (owner,
   * 2026-11-04: panning a cut layer emptied what had just been on screen).
   *
   * @param {object} o
   * @param {string} o.url The layer's address.
   * @param {(url: string) => Promise<object>} o.readJson
   * @param {string} [o.where] @param {string[]} [o.fields] Fields to ask for; `["*"]` for all.
   * @param {string} [o.idField] @param {number} [o.limit] @param {number} [o.keep]
   * @param {() => object} [o.extra] More query parameters, read at each ask (time, for one).
   * @param {(extent) => void} [o.onAsk] Called as each view is asked for.
   * @param {(answer: { features, truncated, extent }) => void} [o.onAnswer]
   * @param {(error: Error, extent) => void} [o.onError]
   */
  function featureSource(ol, o) {
    const esri = new ol.format.EsriJSON();
    const limit = o.limit || 2000;
    const keep = o.keep || 50000;
    const idField = o.idField || "objectid";
    const source = new ol.source.Vector({
      strategy: ol.loadingstrategy.bbox,
      loader: (extent, resolution, projection, success, failure) => {
        if (o.onAsk) o.onAsk(extent);
        const url = `${o.url}/query?` + params({
          where: o.where || "1=1",
          geometry: queryBox(extent).join(","),
          geometryType: "esriGeometryEnvelope",
          inSR: 3857,
          spatialRel: "esriSpatialRelIntersects",
          outFields: [...new Set(o.fields && o.fields.length ? o.fields : ["*"])].join(","),
          returnGeometry: true,
          outSR: 3857,
          resultRecordCount: limit,
          ...(o.extra ? o.extra() : {}),
          f: "json",
        });
        o.readJson(url).then(payload => {
          const features = esri.readFeatures(payload, { featureProjection: "EPSG:3857" });
          // By object id, so a feature an earlier view drew and this one answers again is drawn once.
          for (const feature of features) {
            const id = feature.get(idField);
            if (id !== undefined && id !== null) feature.setId(id);
          }
          source.addFeatures(features);
          keepNearest(ol, source, extent, keep);
          if (o.onAnswer) o.onAnswer({ features, truncated: !!payload.exceededTransferLimit, extent });
          success(features);
        }).catch(e => {
          source.removeLoadedExtent(extent);
          if (o.onError) o.onError(e, extent);
          failure();
        });
      },
    });
    return source;
  }

  function keepNearest(ol, source, extent, keep) {
    const all = source.getFeatures();
    if (all.length <= keep) return;
    const [cx, cy] = ol.extent.getCenter(extent);
    const away = feature => {
      const [x, y] = ol.extent.getCenter(feature.getGeometry().getExtent());
      return (x - cx) * (x - cx) + (y - cy) * (y - cy);
    };
    const farthest = all.map(feature => [away(feature), feature]).sort((a, b) => b[0] - a[0]);
    source.removeFeatures(farthest.slice(0, all.length - keep).map(([, feature]) => feature));
  }

  /**
   * A vector tile layer drawn by its service's own style (`resources/styles/root.json`, or `styleUrl`), in plain
   * `colour` until the style has been read and for good if it cannot be.
   *
   * `sourceLayer`: a VectorTileServer is a service's, not a layer's, and its style has one style layer per service layer.
   * When one names `sourceLayer`, only those are drawn; when none does, nothing is, because a preview that shows every
   * sibling is wrong in a way a blank map would hide (console, 2026-08-17).
   *
   * `fetchFn`, when given, loads the tiles too, so a private service's tiles carry the page's credentials.
   */
  function vectorTileLayer(ol, o) {
    const format = new ol.format.MVT();
    const source = new ol.source.VectorTile({ format, url: `${o.service}/tile/{z}/{y}/{x}.pbf`, maxZoom: 22 });
    if (o.fetchFn) {
      source.setTileLoadFunction((tile, url) => {
        tile.setLoader((extent, resolution, projection) => {
          o.fetchFn(url, {}).then(r => (r.ok ? r.arrayBuffer() : Promise.reject(new Error(String(r.status)))))
            .then(data => tile.setFeatures(format.readFeatures(data, { extent, featureProjection: projection })))
            .catch(() => tile.setState(3));
        });
      });
    }
    const layer = new ol.layer.VectorTile({ declutter: true, source, style: SYM().plainStyle(ol, o.colour || "#1f5fa8") });
    const readJson = o.readJson || jsonReader(o.fetchFn || ((url, init) => fetch(url, init)));
    const ready = readJson(o.styleUrl || `${o.service}/resources/styles/root.json`).then(style => {
      if (!style || !Array.isArray(style.layers)) return null;
      let drawn = style;
      if (o.sourceLayer) {
        const own = style.layers.filter(l => !l["source-layer"] || l["source-layer"] === o.sourceLayer);
        const named = style.layers.some(l => l["source-layer"] === o.sourceLayer);
        drawn = { ...style, layers: named ? own : own.filter(l => !l["source-layer"]) };
      }
      layer.setStyle(VT().glStyle(ol, drawn));
      if (o.onStyle) o.onStyle(drawn);
      return drawn;
    }).catch(() => null);
    return { layer, source, ready };
  }

  /**
   * A map image (MapServer `export`) or an image service (ImageServer `exportImage`, as a PNG so its no-data shows the
   * map beneath). `fetchFn`, when given, loads the pictures, so a private service's carry the page's credentials.
   */
  function imageLayer(ol, o) {
    const imagery = o.kind === "imagery";
    const source = new ol.source.ImageArcGISRest({
      url: o.url,
      ratio: 1,
      params: imagery
        ? { FORMAT: "png", ...(o.renderingRule ? { RENDERINGRULE: JSON.stringify(o.renderingRule) } : {}) }
        : { TRANSPARENT: true },
    });
    if (o.fetchFn) {
      source.setImageLoadFunction((image, src) => {
        o.fetchFn(src, {}).then(r => (r.ok ? r.blob() : Promise.reject(new Error(String(r.status)))))
          .then(blob => {
            const url = URL.createObjectURL(blob);
            const img = image.getImage();
            img.addEventListener("load", () => URL.revokeObjectURL(url), { once: true });
            img.src = url;
          })
          .catch(() => { image.getImage().src = ""; });
      });
    }
    if (o.onError) source.on("imageloaderror", o.onError);
    if (o.onLoad) source.on("imageloadend", o.onLoad);
    return { layer: new ol.layer.Image({ source }), source };
  }

  /**
   * The ground under a map, by ground.js's rule (ADR-020 §4c, ADR-086): the imported grounds this browser or the server
   * chose, each in its own style; else OpenStreetMap's tiles; and with `vendored`, Natural Earth's countries, lakes and
   * a graticule from this origin, for a page that must draw with no route out. Call after `SERVER_GROUND_READY`.
   */
  function groundLayers(ol, o = {}) {
    /* global groundTilesToDraw */
    const chosen = typeof groundTilesToDraw === "function" ? groundTilesToDraw() : [];
    const origin = o.origin || root.location.origin;
    if (chosen.length) {
      return chosen.map(service => {
        const tiles = vectorTileLayer(ol, { service: `${origin}/rest/services/${service}/VectorTileServer`, colour: "#c9d2cc" });
        tiles.layer.setOpacity(0.9);
        return tiles.layer;
      });
    }
    if (!o.vendored) {
      // ground.js's constants are `const`, so they are not properties of window; classic scripts share one global
      // lexical scope, and they are read by name. A page without ground.js gets the same tiles.
      /* global OSM_TILES, OSM_CREDIT */
      return [osmLayer(ol, { crossOrigin: "anonymous" })];
    }
    const at = name => `${origin}/console/${name}`;
    const geojson = new ol.format.GeoJSON();
    const vector = (file, style, extra = {}) => new ol.layer.Vector({
      source: new ol.source.Vector({ url: at(file), format: geojson, attributions: extra.credit }),
      style, ...extra.range,
    });
    const fill = (colour, edge, width) => new ol.style.Style({
      fill: new ol.style.Fill({ color: colour }), stroke: new ol.style.Stroke({ color: edge, width }),
    });
    return [
      vector("ground-countries.geojson", fill("#f3f1ea", "#bac4be", 0.8), { credit: "Natural Earth (public domain)" }),
      vector("ground-lakes.geojson", fill("#dce7ec", "#bac4be", 0.5)),
      vector("ground-graticule.geojson", new ol.style.Style({ stroke: new ol.style.Stroke({ color: "rgba(176,190,184,0.43)", width: 0.7 }) }),
        { range: scaleRange({ maxScale: 4000000 }) }),
    ];
  }

  /** OpenStreetMap's tiles, credited, from ground.js's address when the page has it. One place for every 2D map. */
  function osmLayer(ol, o = {}) {
    /* global OSM_TILES, OSM_CREDIT */
    const url = typeof OSM_TILES === "string" ? OSM_TILES : "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
    const credit = typeof OSM_CREDIT === "string" ? OSM_CREDIT : "© OpenStreetMap contributors";
    return new ol.layer.Tile({ source: new ol.source.XYZ({ url, attributions: credit, maxZoom: 19, ...(o.crossOrigin ? { crossOrigin: o.crossOrigin } : {}) }) });
  }

  /**
   * A web map's basemap as Studio's maps draw it: none when it lists no layers, OpenStreetMap when it names it, its vector
   * tile layers in their own style (vector-tiles.js), and OpenStreetMap for a basemap of only other kinds or no basemap at
   * all. Was written out three times in dashboard.js until 2026-12-25 (ADR-366 item 7). `fetchJson` reads a style with
   * the page's token.
   */
  function basemapLayers(ol, baseMap, o = {}) {
    const listed = baseMap && Array.isArray(baseMap.baseMapLayers) ? baseMap.baseMapLayers : null;
    const vt = VT();
    const vector = listed && vt ? vt.basemapLayers(ol, listed, {
      fetchJson: o.fetchJson, fetchTile: o.fetchTile, plainStyle: SYM().plainStyle(ol, "#b8c2cc"), origin: o.origin || root.location.origin, maxZoom: o.maxZoom,
    }).map(made => made.layer) : [];
    const osmNamed = !!listed && listed.some(l => l && l.layerType === "OpenStreetMap");
    const osmVisible = !!listed && listed.some(l => l && l.layerType === "OpenStreetMap" && l.visibility !== false);
    const osm = !listed || (listed.length > 0 && !vector.length && !osmNamed) || osmVisible;
    return [...(osm ? [osmLayer(ol)] : []), ...vector];
  }

  /**
   * A layer's renderer as a style and the rows its legend shows — simple, unique value, class breaks — for the maps
   * that list a legend beside the drawing (dashboards, experiences). Moved from dashboard.js (ADR-366 item 7).
   * @returns {{ style, legend: { label: string, colour: string, symbol?: object }[] }}
   */
  function rendererLook(ol, drawingInfo, fallback) {
    const sym = SYM();
    // dashboard-core.js colourOf's rule, kept so a legend row's colour reads as it did: a CSS string as it is, an Esri
    // array as rgba() with its alpha to three places, anything else the fallback.
    const css = (rgba, other) => {
      if (typeof rgba === "string") return rgba;
      if (!Array.isArray(rgba) || rgba.length < 3 || rgba.slice(0, 3).some(c => !(Number(c) >= 0))) return other;
      const a = rgba.length > 3 ? Math.max(0, Math.min(255, Number(rgba[3]))) / 255 : 1;
      return `rgba(${rgba.slice(0, 3).map(Number).join(", ")}, ${Math.round(a * 1000) / 1000})`;
    };
    const renderer = sym.whole(drawingInfo && drawingInfo.renderer);
    const plain = sym.plainStyle(ol, fallback);
    const known = symbol => (root.GraticulaCim && root.GraticulaCim.isCim(symbol) ? symbolColour(symbol) || fallback : css(symbol && symbol.color, fallback));
    if (!renderer) return { style: plain, legend: [{ label: "", colour: fallback }] };
    const classes = sym.classStyle(ol, renderer, fallback);
    if (classes && renderer.type === "uniqueValue") {
      return { style: classes.style,
        legend: (renderer.uniqueValueInfos || []).map(u => ({ label: u.label || String(u.value), colour: known(u.symbol), symbol: u.symbol }))
          .concat(renderer.defaultSymbol ? [{ label: renderer.defaultLabel || "Others", colour: known(renderer.defaultSymbol), symbol: renderer.defaultSymbol }] : []) };
    }
    if (classes && renderer.type === "classBreaks") {
      const breaks = [...(renderer.classBreakInfos || [])].sort((a, b) => Number(a.classMaxValue) - Number(b.classMaxValue));
      return { style: classes.style,
        legend: breaks.map(b => ({ label: b.label || `≤ ${b.classMaxValue}`, colour: known(b.symbol), symbol: b.symbol })) };
    }
    return { style: sym.symbolStyle(ol, renderer.symbol, fallback, !!(renderer.symbolLayerDrawing && renderer.symbolLayerDrawing.useSymbolLayerDrawing)) || plain,
      legend: [{ label: "", colour: known(renderer.symbol), symbol: renderer.symbol }] };
  }

  // ----------------------------------------------------------------------------- the map view

  /** An ArcGIS extent (with its spatialReference) in Web Mercator, or null. */
  function mercatorExtent(ol, box) {
    if (!box || !Number.isFinite(Number(box.xmin))) return null;
    const reference = box.spatialReference || {};
    const wkid = reference.latestWkid || reference.wkid || 4326;
    const corners = [Number(box.xmin), Number(box.ymin), Number(box.xmax), Number(box.ymax)];
    if (wkid === 3857 || wkid === 102100 || wkid === 102113) return corners;
    try { return ol.proj.transformExtent(corners, `EPSG:${wkid}`, "EPSG:3857"); } catch { return null; }
  }

  /**
   * A map in a container. Web Mercator, named rather than inherited: hosted data is stored in 3857 (ADR-021), so what is
   * on screen is the geometry as stored.
   *
   * @param {object} o
   * @param {HTMLElement|string} o.container
   * @param {typeof fetch} [o.fetch] The page's fetch, credentials on its own origin only. Defaults to `fetch`.
   * @param {string} [o.basemapUrl] An XYZ template the reader chose; replaces the ground.
   * @param {string} [o.basemapCredit]
   * @param {string} [o.background] The colour under the ground — the sea.
   * @param {boolean} [o.vendoredGround] Natural Earth instead of OpenStreetMap when no tiles are chosen.
   * @param {(key: string) => string} [o.t] The page's translator, for the popup's few words.
   */
  class MapView {
    constructor(o) {
      const ol = root.ol;
      this.ol = ol;
      this.options = o;
      this.container = typeof o.container === "string" ? document.getElementById(o.container) : o.container;
      this.fetch = o.fetch || ((url, init) => fetch(url, init));
      this.readJson = jsonReader(this.fetch);
      this.t = o.t || (s => s);
      this.layers = new Set();
      this.listeners = { scale: new Set(), stable: new Set() };

      if (o.background) this.container.style.background = o.background;
      // The map is a stop in the tab order with a name, its arrows pan it and its + and - zoom it, and Enter or Space
      // shows what is at its centre, as Map Viewer's does (ux round 92, 2D 1).
      this.container.classList.add("gjsMap");
      if (this.container.getAttribute("tabindex") !== "0") this.container.setAttribute("tabindex", "0");
      if (!this.container.hasAttribute("aria-label")) this.container.setAttribute("aria-label", this.t("Map. The arrow keys move it; Enter shows what is at its centre."));

      this.ground = o.basemapUrl
        ? [new ol.layer.Tile({ source: new ol.source.XYZ({ url: o.basemapUrl, attributions: o.basemapCredit || undefined, crossOrigin: "anonymous" }) })]
        : groundLayers(ol, { vendored: o.vendoredGround });
      this.ground.forEach(l => l.setZIndex(0));

      this.engine = new ol.Map({
        target: this.container,
        layers: [...this.ground],
        view: new ol.View({ projection: "EPSG:3857", center: [0, 0], zoom: 1 }),
        // The wheel zooms a map that has the focus: in a page that scrolls, a wheel passing over the map scrolls the page
        // (ux round 92, 2D). A page whose map is the page itself says so with `wheelWithoutFocus`.
        interactions: ol.interaction.defaults.defaults({ onFocusOnly: !o.wheelWithoutFocus }),
        keyboardEventTarget: this.container,
        controls: ol.control.defaults.defaults({
          attribution: true,
          attributionOptions: { tipLabel: this.t("Attributions") },
          zoomOptions: { zoomInTipLabel: this.t("Zoom in"), zoomOutTipLabel: this.t("Zoom out") },
          rotateOptions: { tipLabel: this.t("Reset rotation") },
        }),
      });
      this.container.addEventListener("keydown", event => {
        if (event.target !== this.container || (event.key !== "Enter" && event.key !== " ")) return;
        event.preventDefault();
        const size = this.engine.getSize();
        if (!size) return;
        const centre = this.engine.getView().getCenter();
        this.identify(this.engine.getPixelFromCoordinate(centre), centre, { fromKeyboard: true });
      });

      if (root.GraticulaCim) root.GraticulaCim.playControl(ol, this.engine, this.t);

      this.popup = new Popup(this);
      this.engine.on("singleclick", event => this.identify(event.pixel, event.coordinate));
      // "stable": the map has stopped moving — what the SDK called `stationary`.
      this.engine.on("moveend", () => {
        const scale = this.scale;
        for (const fn of [...this.listeners.stable]) fn(scale);
      });
      this.engine.getView().on("change:resolution", () => {
        const scale = this.scale;
        for (const fn of [...this.listeners.scale]) fn(scale);
      });
    }

    /** Settles once the map has a size and has drawn once; rejects after `timeout` ms, because a hang is not a rejection. */
    when(timeout = 15000) {
      if (this._ready) return this._ready;
      this._ready = new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(new Error(
          "The map did not become ready within 15 seconds. It is usually its panel being hidden or having no height.")), timeout);
        const check = () => {
          const size = this.engine.getSize();
          if (size && size[0] > 0 && size[1] > 0) { clearTimeout(timer); resolve(this); return true; }
          return false;
        };
        if (check()) return;
        this.engine.updateSize();
        if (check()) return;
        const observer = new ResizeObserver(() => { this.engine.updateSize(); if (check()) observer.disconnect(); });
        observer.observe(this.container);
      });
      return this._ready;
    }

    /** The scale denominator the map is drawn at. */
    get scale() {
      const resolution = this.engine.getView().getResolution();
      return resolution ? scaleOf(resolution) : 0;
    }

    /** `on("scale" | "stable", fn)` → a handle with `remove()`. "scale" fires as the zoom changes, "stable" when a move ends. */
    on(name, fn) {
      const set = this.listeners[name];
      if (!set) throw new Error(`No "${name}" event on a MapView.`);
      set.add(fn);
      return { remove: () => set.delete(fn) };
    }

    /**
     * Moves the map to an ArcGIS extent (or a Web Mercator array), grown by `expand`. Resolves when it is there.
     * @returns {Promise<boolean>} false when the extent could not be read.
     */
    goTo(extent, expand = 1) {
      // `{ center: [longitude, latitude], scale }` or `{ scale }`: a point and a scale rather than a box.
      if (extent && !Array.isArray(extent) && extent.xmin === undefined && (extent.center || extent.scale)) {
        const view = this.engine.getView();
        if (extent.center) view.setCenter(this.ol.proj.fromLonLat(extent.center));
        if (extent.scale) view.setResolution(extent.scale * PER_SCALE);
        return Promise.resolve(true);
      }
      const box = Array.isArray(extent) ? extent : mercatorExtent(this.ol, extent);
      if (!box) return Promise.resolve(false);
      const target = box.slice();
      // scaleFromCenter changes the array it is given and returns nothing.
      if (expand !== 1) this.ol.extent.scaleFromCenter(target, expand);
      this.engine.getView().fit(target, { size: this.engine.getSize(), duration: 0 });
      return Promise.resolve(true);
    }

    /** Goes to the scale `denominator`, keeping the centre. */
    goToScale(denominator) {
      this.engine.getView().setResolution(denominator * PER_SCALE / 1.001);
    }

    /**
     * A FeatureServer layer, drawn from its document's renderer and labels, its features asked for by view.
     * @param {object} o
     * @param {string} o.url @param {object} o.doc The layer document, already read.
     * @param {string} [o.title] @param {boolean} [o.popup] Fields in a popup on click; default true.
     * @param {string} [o.colour] For a document with no renderer.
     * @param {(e: Error) => void} [o.onError]
     */
    addFeatureLayer(o) {
      const ol = this.ol;
      const doc = o.doc || {};
      const renderer = rendererStyle(ol, doc, o.colour || "#1f5fa8");
      const label = labelOf(doc.drawingInfo && doc.drawingInfo.labelingInfo);
      const fields = o.popup === false
        ? [doc.objectIdField || "objectid", ...renderer.fields, label && label.field].filter(Boolean)
        : ["*"];
      const source = featureSource(ol, {
        url: o.url, readJson: this.readJson, fields, idField: doc.objectIdField || "objectid",
        onError: e => o.onError && o.onError(e),
      });
      const drawn = new ol.layer.Vector({ source, style: renderer.style });
      const parts = [drawn];
      if (label) parts.push(new ol.layer.Vector({ source, style: labelStyle(ol, label), declutter: true, ...scaleRange(label) }));
      const range = scaleRange(doc, 1.001);
      for (const part of parts) {
        if (range.maxResolution) part.setMaxResolution(range.maxResolution);
        if (range.minResolution) part.setMinResolution(range.minResolution);
      }
      const group = new ol.layer.Group({ layers: parts, zIndex: 10 + this.layers.size });
      const handle = this._add({
        kind: "feature", group, title: o.title || doc.name || "", popup: o.popup !== false, doc, popupInfo: o.popupInfo || null,
        hits: layer => parts.includes(layer) && layer === drawn,
        fullExtent: doc.extent || doc.fullExtent || null,
      });
      return handle;
    }

    /**
     * A vector tile layer from a VectorTileServer, drawn by its style. `sourceLayer` limits it to one service layer.
     * @returns a handle whose `ready` settles with the style once read (or null), and whose `fullExtent` is then known.
     */
    addVectorTileLayer(o) {
      const tiles = vectorTileLayer(this.ol, { service: o.service, styleUrl: o.styleUrl, sourceLayer: o.sourceLayer, fetchFn: this.fetch, readJson: this.readJson, colour: o.colour });
      const group = new this.ol.layer.Group({ layers: [tiles.layer], zIndex: 10 + this.layers.size });
      const handle = this._add({ kind: "tiles", group, title: o.title || "", popup: o.popup !== false, hits: layer => layer === tiles.layer, fullExtent: null });
      handle.ready = Promise.all([
        tiles.ready,
        this.readJson(`${o.service}?f=json`).then(d => { handle.fullExtent = d.fullExtent || d.initialExtent || null; handle.doc = d; }).catch(() => {}),
      ]).then(([style]) => style);
      return handle;
    }

    /** A map image or an image service. `kind` is "image" (MapServer) or "imagery" (ImageServer). */
    addImageLayer(o) {
      const image = imageLayer(this.ol, { url: o.url, kind: o.kind, renderingRule: o.renderingRule, fetchFn: this.fetch, onError: o.onError });
      const group = new this.ol.layer.Group({ layers: [image.layer], zIndex: 10 + this.layers.size });
      return this._add({ kind: o.kind || "image", group, title: o.title || "", popup: false, hits: () => false, fullExtent: o.fullExtent || null });
    }

    _add(entry) {
      this.engine.addLayer(entry.group);
      this.layers.add(entry);
      entry.remove = () => {
        this.engine.removeLayer(entry.group);
        this.layers.delete(entry);
        for (const part of entry.group.getLayers().getArray()) { try { part.dispose(); } catch { /* gone */ } }
        if (this.popup.entry === entry) this.popup.close();
      };
      entry.setVisible = on => entry.group.setVisible(!!on);
      entry.setOpacity = value => entry.group.setOpacity(Number(value));
      return entry;
    }

    /** Takes every layer off, the ground staying. */
    clear() {
      for (const entry of [...this.layers]) entry.remove();
    }

    /**
     * What a click landed on: the features of layers that offer a popup, read off what was drawn at that pixel — no
     * second request, so the values shown are the ones the map drew (for tiles, the tags this server put in each tile).
     */
    identify(pixel, coordinate, how = {}) {
      const found = [];
      this.engine.forEachFeatureAtPixel(pixel, (feature, layer) => {
        const entry = [...this.layers].find(e => e.popup && layer && e.hits(layer));
        if (entry && found.length < 50) found.push({ entry, feature });
      }, { hitTolerance: 4 });
      if (!found.length) {
        this.popup.close();
        // From the keyboard, nothing found is said: a click on nothing needs no words, a key pressed does.
        if (how.fromKeyboard) this.popup.note(this.t("Nothing is at the centre of the map."));
        return;
      }
      this.popup.open(found, coordinate);
    }

    destroy() {
      this.popup.close();
      this.engine.setTarget(null);
      this.engine.dispose();
      this.layers.clear();
    }
  }

  /**
   * The popup: docked in the map's top right, so its header stays inside a short panel (the reason the console docked
   * the SDK's). Focus moves into it when it opens, Escape closes it and returns focus to the map, and Previous/Next page
   * through what one click found — the three things the console's UX reviews asked of the SDK's popup.
   */
  /** A feature's own name: its layer's display field, else a field called name, title or label. */
  function nameOf(attributes, info) {
    const keys = Object.keys(attributes || {});
    const pick = want => keys.find(k => k.toLowerCase() === String(want).toLowerCase());
    const field = (info && info.displayField && pick(info.displayField)) || pick("name") || pick("title") || pick("label");
    const v = field ? attributes[field] : null;
    return v === null || v === undefined || v === "" ? "" : String(v);
  }

  class Popup {
    constructor(view) {
      this.view = view;
      this.el = document.createElement("section");
      this.el.className = "gjsPopup";
      this.el.hidden = true;
      this.el.setAttribute("role", "dialog");
      this.el.setAttribute("aria-label", view.t("Feature details"));
      this.el.tabIndex = -1;
      if (getComputedStyle(view.container).position === "static") view.container.style.position = "relative";
      view.container.append(this.el);
      this.el.addEventListener("keydown", e => { if (e.key === "Escape") { e.stopPropagation(); this.close(true); } });
      this.el.addEventListener("click", e => {
        const act = e.target.closest("[data-gjs]");
        if (!act) return;
        if (act.dataset.gjs === "close") this.close(true);
        if (act.dataset.gjs === "prev") this.show(this.at - 1, "prev");
        if (act.dataset.gjs === "next") this.show(this.at + 1, "next");
      });
      view.container.addEventListener("keydown", e => { if (e.key === "Escape" && !this.el.hidden) this.close(true); });
      ensurePopupCss();
    }

    open(found, coordinate) {
      this.found = found;
      this.coordinate = coordinate;
      this.show(0, null);
    }

    show(index, pager) {
      const n = this.found.length;
      this.at = (index + n) % n;
      const { entry, feature } = this.found[this.at];
      this.entry = entry;
      const t = this.view.t;
      const props = feature.getProperties ? feature.getProperties() : {};
      const attributes = Object.fromEntries(Object.entries(props).filter(([k, v]) => k !== "geometry" && k !== "layer" && (typeof v !== "object" || v === null)));
      const info = entry.doc || null;
      const card = root.GraticulaPopupCard;
      // Named by the feature, not its layer, and without the database's own fields, as Map Viewer's card is (ux round
      // 92, 2D 2): the pop-up's title where the map gives one, the layer's display field, then a name of its own.
      const titled = card && entry.popupInfo ? card.titleText(entry.popupInfo, { attributes, info }) : "";
      const shown = titled || nameOf(attributes, info) || entry.title || t("Feature");
      const body = card
        ? card.markup(entry.popupInfo || null, { attributes, info })
        : `<table><tbody>${Object.entries(attributes).map(([k, v]) => `<tr><th scope="row">${escape(k)}</th><td>${escape(v === null ? "" : v)}</td></tr>`).join("")}</tbody></table>`;
      this.el.innerHTML = `<header><h2 translate="no">${escape(shown)}</h2>${n > 1
        ? `<span class="gjsCount">${escape(t("{0} of {1}").replace("{0}", this.at + 1).replace("{1}", n))}</span>
           <button type="button" data-gjs="prev" aria-label="${escape(t("Previous feature"))}">‹</button>
           <button type="button" data-gjs="next" aria-label="${escape(t("Next feature"))}">›</button>` : ""}
        <button type="button" data-gjs="close" aria-label="${escape(t("Close"))}">×</button></header>
        ${entry.title && entry.title !== shown ? `<p class="gjsLayer" translate="no">${escape(entry.title)}</p>` : ""}
        <div class="gjsBody">${Object.keys(attributes).length ? body : `<p>${escape(t("(no attributes)"))}</p>`}</div>`;
      this.el.setAttribute("aria-label", shown);
      this.el.hidden = false;
      this.light(feature);
      this.clear();
      // After Previous or Next the focus stays on the button pressed, which a redraw would otherwise drop.
      const target = (pager && this.el.querySelector(`[data-gjs="${pager}"]`)) || this.el.querySelector("[data-gjs=close]");
      requestAnimationFrame(() => (target || this.el).focus());
    }

    /** The feature shown, outlined on the map, as Map Viewer outlines it. */
    light(feature) {
      const ol = this.view.ol;
      if (!this.lit) {
        const ink = "#00b7ff";
        this.lit = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 1000, style: new ol.style.Style({
          stroke: new ol.style.Stroke({ color: ink, width: 3 }), fill: new ol.style.Fill({ color: "rgba(0,183,255,0.15)" }),
          image: new ol.style.Circle({ radius: 9, stroke: new ol.style.Stroke({ color: ink, width: 3 }) }) }) });
        this.view.engine.addLayer(this.lit);
      }
      const src = this.lit.getSource();
      src.clear();
      if (!feature) return;
      let whole = feature;
      // A vector tile's feature is drawn, not kept: it is made a feature to be drawn again.
      if (typeof feature.setGeometry !== "function" && ol.render && ol.render.Feature && ol.render.Feature.toFeature) {
        try { whole = ol.render.Feature.toFeature(feature); } catch { whole = null; }
      }
      if (whole && whole.getGeometry && whole.getGeometry()) src.addFeature(new ol.Feature(whole.getGeometry().clone ? whole.getGeometry().clone() : whole.getGeometry()));
    }

    /**
     * The map moved so the point clicked is not under the card: the card is docked in a corner and covered what it
     * described (ux round 92, 2D 2). Only by as much as it takes.
     */
    clear() {
      if (!this.coordinate) return;
      const map = this.view.engine;
      requestAnimationFrame(() => {
        const size = map.getSize();
        if (!size || this.el.hidden) return;
        const pixel = map.getPixelFromCoordinate(this.coordinate);
        if (!pixel) return;
        const box = this.view.container.getBoundingClientRect(), card = this.el.getBoundingClientRect();
        const left = card.left - box.left - 16, right = card.right - box.left + 16, bottom = card.bottom - box.top + 16;
        if (pixel[0] < left || pixel[0] > right || pixel[1] > bottom) return;
        const rtl = getComputedStyle(this.view.container).direction === "rtl";
        // Into the free side's middle when the card leaves room beside it, below the card when it does not.
        const room = rtl ? size[0] - right : left;
        const goal = room > 120 ? [rtl ? right + room / 2 : room / 2, pixel[1]] : [pixel[0], Math.min(size[1] - 24, bottom + (size[1] - bottom) / 2)];
        const view = map.getView(), res = view.getResolution(), c = view.getCenter();
        view.animate({ center: [c[0] + (pixel[0] - goal[0]) * res, c[1] - (pixel[1] - goal[1]) * res], duration: root.matchMedia && root.matchMedia("(prefers-reduced-motion: reduce)").matches ? 0 : 250 });
      });
    }

    /** A sentence said without a card: what a key pressed on the map found when it found nothing. */
    note(text) {
      if (!this.said) {
        this.said = document.createElement("p");
        this.said.className = "gjsSaid";
        this.said.setAttribute("role", "status");
        this.view.container.append(this.said);
      }
      this.said.textContent = "";
      requestAnimationFrame(() => { this.said.textContent = text; });
    }

    close(returnFocus) {
      if (this.lit) this.lit.getSource().clear();
      if (this.el.hidden) return;
      this.el.hidden = true;
      this.entry = null;
      if (returnFocus) this.view.container.focus();
    }

    get visible() { return !this.el.hidden; }
  }

  let popupCss = false;
  function ensurePopupCss() {
    if (popupCss || document.getElementById("gjs-css")) { popupCss = true; return; }
    popupCss = true;
    const css = document.createElement("style");
    css.id = "gjs-css";
    css.textContent = `
.gjsPopup{position:absolute;inset-block-start:8px;inset-inline-end:8px;z-index:5;min-width:min(240px,calc(100% - 16px));max-width:min(360px,calc(100% - 16px));max-height:calc(100% - 16px);overflow:auto;
  background:var(--surface,#fff);color:var(--text,#1f2933);border:1px solid var(--line,#c9d2cc);border-radius:4px;box-shadow:0 2px 8px rgba(0,0,0,.18);font-size:13px}
.gjsPopup header{display:flex;align-items:center;gap:4px;padding:6px 6px 6px 10px;border-block-end:1px solid var(--line,#c9d2cc);position:sticky;top:0;background:inherit}
.gjsPopup h2{font-size:14px;margin:0;flex:1;overflow-wrap:anywhere}
.gjsPopup button{min-width:32px;min-height:32px;border:1px solid transparent;background:transparent;color:inherit;font-size:18px;line-height:1;border-radius:4px;cursor:pointer}
.gjsPopup button:hover{background:var(--hover,rgba(0,0,0,.06))}
.gjsPopup button:focus-visible{outline:2px solid var(--focus,#1f5fa8);outline-offset:1px}
.gjsPopup .gjsCount{font-size:12px;opacity:.8}
.gjsPopup table{border-collapse:collapse;width:100%}
.gjsPopup th,.gjsPopup td{text-align:start;vertical-align:top;padding:4px 10px;border-block-end:1px solid var(--line-soft,#eef1ef);overflow-wrap:anywhere}
.gjsPopup th{font-weight:600;width:40%}
.gjsPopup p{margin:8px 10px}
.gjsPopup .gjsLayer{margin:6px 10px 0;font-size:12px;opacity:.8}
.gjsPopup .gjsBody table{border-collapse:collapse;width:100%}
.gjsSaid{position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0);white-space:nowrap}
.gjsMap:focus-visible{outline:2px solid var(--accent,#1f5fa8);outline-offset:-2px}
.gjsMap .ol-control button{min-width:32px;min-height:32px;font-size:18px}
.gjsMap .ol-control button:focus-visible{outline:2px solid var(--accent,#1f5fa8);outline-offset:1px}
.gjsMap .ol-zoom{inset-inline-start:.5em;left:auto;right:auto}
.gjsMap .ol-rotate{inset-inline-end:.5em;right:auto;left:auto}`;
    document.head.append(css);
  }

  Object.assign(G, {
    version: "1.0.0",
    escape, hex, scaleRange, scaleOf, PER_SCALE, params, queryBox, jsonReader, mercatorExtent,
    rendererStyle, symbolColour, swatches, labelOf, labelStyle,
    featureSource, vectorTileLayer, imageLayer, groundLayers, osmLayer, basemapLayers, rendererLook,
    MapView,
  });

  if (typeof module === "object" && module.exports) module.exports = G;
})(typeof window !== "undefined" ? window : globalThis);
