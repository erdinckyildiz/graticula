/*
  graticula-scene.js — scenes for graticula.js, on CesiumJS. ADR-366 (2026-12-25).

  Until ADR-366 Scene Viewer and Experience Builder's scene widget were the ArcGIS Maps SDK, which Esri's terms do not
  allow in this product. This file is what replaced it: a web scene is read as the document it is (the Web Scene
  specification's JSON), its layers are objects of ours that carry their JSON, and `SceneView` draws them with CesiumJS,
  vendored under vendor/cesium/ (Apache-2.0).

  <b>Cesium ion is never used.</b> No access token is set, no default imagery, terrain or geocoder is asked for: what is
  drawn is what the scene names, and a scene that names nothing draws a plain globe. ADR-366 condition 4.

  <b>Our API, the engine behind it.</b> No Cesium type is in what callers are given. A page that needs Cesium for
  something not offered here reads `view.engine` (the CesiumWidget) and says so where it does; that is a gap here.

  Parts, all under `Graticula.scene`:
  - `load()` — Cesium, once, from this origin.
  - `Collection` — an ordered list that says when it changes.
  - `Layer` — one operational layer: `type`, `title`, `url`, `visible`, `opacity`, `renderer`, `popupTemplate`,
    `elevationInfo`, … watched; `load()` reads its service; `toJSON()` writes it back. `Layer.fromUrl`, `Layer.fromItem`.
  - `WebScene` — a scene document: layers, basemap, ground, slides, initial view; `load()` from a portal item.
  - `SceneView` — draws a WebScene in a container; camera, `goTo`, `hitTest`, popup, environment, screenshots.
  - `Slide` — a slide: `createFrom(view)`, `applyTo(view)`.
*/
(function (root) {
  "use strict";

  const G = root.Graticula = root.Graticula || {};
  const S = G.scene = G.scene || {};
  let C = null; // Cesium, once loaded

  // ----------------------------------------------------------------------------- loading

  let loading = null;

  /** Loads CesiumJS from vendor/cesium/ on this origin, once. Resolves with nothing a caller needs to hold. */
  function load() {
    if (C) return Promise.resolve();
    if (!loading) {
      loading = new Promise((resolve, reject) => {
        const base = new URL("vendor/cesium/", document.baseURI).href;
        root.CESIUM_BASE_URL = base;
        const css = document.createElement("link");
        css.rel = "stylesheet";
        css.href = base + "Widgets/widgets.css";
        document.head.append(css);
        const script = document.createElement("script");
        script.src = base + "Cesium.js";
        script.onload = () => {
          C = root.Cesium;
          // ADR-366 condition 4: no ion. An empty token makes any ion request fail rather than use Cesium's demo key.
          C.Ion.defaultAccessToken = "";
          // The bundle carries its workers as one inline string and starts them from blob: addresses, which script-src
          // 'self' refuses. Without that string Cesium starts the same workers from vendor/cesium/Workers/ on this
          // origin, as module workers, which the policy allows.
          try { delete root.CESIUM_WORKERS; } catch { root.CESIUM_WORKERS = undefined; }
          // Cesium's own credit is the ion logo, which would say this scene uses a service it never calls. The library
          // is still credited, by name.
          C.CreditDisplay.cesiumCredit = new C.Credit('<a href="https://cesium.com/platform/cesiumjs/" target="_blank" rel="noopener">CesiumJS</a>', true);
          resolve();
        };
        script.onerror = () => { loading = null; reject(new Error("the 3D library could not be loaded from this server")); };
        document.head.append(script);
      });
    }
    return loading;
  }

  // ----------------------------------------------------------------------------- small parts

  const escape = v => String(v ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const copy = v => (v === undefined ? undefined : JSON.parse(JSON.stringify(v)));
  let ids = 0;
  const newId = () => `gjs${Date.now().toString(36)}${(ids++).toString(36)}`;

  /** Credentials for this origin only: a token in the Authorization header, never in a URL (ADR-015 §4). */
  let tokenOf = () => null;
  function setToken(fn) { tokenOf = typeof fn === "function" ? fn : () => fn; }
  const ownOrigin = url => { try { return new URL(url, location.href).origin === location.origin; } catch { return false; } };
  function headersFor(url) {
    const token = tokenOf();
    return token && ownOrigin(url) ? { Authorization: "Bearer " + token } : {};
  }
  async function fetchFor(url, init = {}) {
    const own = ownOrigin(url);
    return fetch(url, own ? { credentials: "same-origin", ...init, headers: { ...(init.headers || {}), ...headersFor(url) } }
      : { ...init, credentials: "omit" });
  }

  /** The most features a scene draws from one feature layer; past it the layer reports `truncated`. */
  const MAX_SCENE_FEATURES = 20000;

  /** A web tile layer's deepest level: its own tiling scheme's last level, else 19 for OpenStreetMap's tiles, else 22. */
  function webTileMaxLevel(layer, template) {
    const info = layer.tileInfo || (layer._json && layer._json.tileInfo);
    const lods = info && info.lods;
    if (Array.isArray(lods) && lods.length) {
      const top = Math.max(...lods.map(l => Number(l.level)).filter(Number.isFinite));
      if (Number.isFinite(top)) return top;
    }
    return /(^|\/\/|\.)tile\.openstreetmap\.org\//i.test(template) ? 19 : 22;
  }

  async function readJson(url) {
    const response = await fetchFor(url, { headers: { Accept: "application/json" } });
    const text = await response.text();
    let body = null;
    try { body = text ? JSON.parse(text) : null; } catch { /* not JSON */ }
    const envelope = body && typeof body === "object" && body.error;
    if (!response.ok || envelope) {
      const e = new Error((envelope && envelope.message) || `${response.status} ${response.statusText || ""}`.trim());
      e.status = (envelope && Number(envelope.code)) || response.status;
      throw e;
    }
    return body;
  }
  const withF = (url, f = "json") => url + (url.includes("?") ? "&" : "?") + "f=" + f;
  /** A Cesium Resource carrying this origin's credentials, and a layer's own query parameters when it has any. */
  const resource = (url, params) => new C.Resource({ url, headers: headersFor(url), queryParameters: params || undefined });

  /** An object whose named properties call `watch` callbacks when they change. */
  class Watchable {
    constructor() { Object.defineProperty(this, "_watchers", { value: new Map() }); }
    watch(name, fn) {
      const names = Array.isArray(name) ? name : String(name).split(",").map(s => s.trim());
      for (const n of names) {
        if (!this._watchers.has(n)) this._watchers.set(n, new Set());
        this._watchers.get(n).add(fn);
      }
      return { remove: () => names.forEach(n => this._watchers.get(n)?.delete(fn)) };
    }
    _notify(name, value, old) {
      // Over a copy: a listener that removes itself and listens again would otherwise be called again without end.
      for (const fn of [...(this._watchers.get(name) || [])]) { try { fn(value, old, name, this); } catch (e) { console.error(e); } }
    }
    /** An event, as the SDK's objects have them (`layer.on("edits", …)`): kept apart from the watched properties. */
    on(name, fn) { return this.watch("event:" + name, fn); }
    emit(name, event) { this._notify("event:" + name, event); }
  }
  function watched(cls, names) {
    for (const name of names) {
      Object.defineProperty(cls.prototype, name, {
        get() { return this["_" + name]; },
        set(v) {
          const norm = cls.normalise && cls.normalise[name];
          if (norm) v = norm(v, this);
          const old = this["_" + name]; this["_" + name] = v; if (old !== v) this._notify(name, v, old);
        },
        enumerable: true, configurable: true,
      });
    }
  }

  /** An ordered list that says when it changes: `on("change", ({ added, removed, moved }) => …)`. */
  class Collection {
    constructor(items = []) { this.items = [...items]; this._on = new Set(); }
    get length() { return this.items.length; }
    getItemAt(i) { return this.items[i]; }
    toArray() { return [...this.items]; }
    indexOf(item) { return this.items.indexOf(item); }
    includes(item) { return this.items.includes(item); }
    find(fn) { return this.items.find(fn); }
    filter(fn) { return this.items.filter(fn); }
    map(fn) { return this.items.map(fn); }
    some(fn) { return this.items.some(fn); }
    forEach(fn) { this.items.forEach(fn); }
    [Symbol.iterator]() { return this.items[Symbol.iterator](); }
    add(item, index) {
      if (this.items.includes(item)) return item;
      if (index === undefined || index < 0 || index > this.items.length) this.items.push(item); else this.items.splice(index, 0, item);
      this._emit({ added: [item], removed: [], moved: [] });
      return item;
    }
    addMany(list, index) { for (const [k, item] of [...list].entries()) this.add(item, index === undefined ? undefined : index + k); }
    remove(item) {
      const i = this.items.indexOf(item);
      if (i < 0) return null;
      this.items.splice(i, 1);
      this._emit({ added: [], removed: [item], moved: [] });
      return item;
    }
    removeAll() { const gone = this.items.splice(0); if (gone.length) this._emit({ added: [], removed: gone, moved: [] }); }
    /** As an array's: takes `count` items away at `start` and puts `adding` there. Answers what was taken. */
    splice(start, count, ...adding) {
      const gone = this.items.splice(start, count, ...adding.filter(x => !this.items.includes(x)));
      if (gone.length || adding.length) this._emit({ added: adding, removed: gone, moved: [] });
      return gone;
    }
    reorder(item, index) {
      const i = this.items.indexOf(item);
      if (i < 0) return;
      this.items.splice(i, 1);
      this.items.splice(Math.max(0, Math.min(index, this.items.length)), 0, item);
      this._emit({ added: [], removed: [], moved: [item] });
    }
    on(name, fn) { if (name !== "change") throw new Error(`No "${name}" event on a Collection.`); this._on.add(fn); return { remove: () => this._on.delete(fn) }; }
    _emit(change) { for (const fn of [...this._on]) { try { fn(change); } catch (e) { console.error(e); } } }
  }

  // ----------------------------------------------------------------------------- layers

  /** Web Scene `layerType` → the kind this file and Scene Viewer call a layer by, and back. */
  const TYPE_OF = {
    ArcGISFeatureLayer: "feature", ArcGISSceneServiceLayer: "scene", BuildingSceneLayer: "building-scene",
    PointCloudLayer: "point-cloud", IntegratedMeshLayer: "integrated-mesh", IntegratedMesh3DTilesLayer: "integrated-mesh-3dtiles",
    GaussianSplatLayer: "gaussian-splat", GroupLayer: "group", ArcGISImageServiceLayer: "imagery",
    ArcGISTiledImageServiceLayer: "imagery-tile", ArcGISMapServiceLayer: "map-image", ArcGISTiledMapServiceLayer: "tile",
    VectorTileLayer: "vector-tile", WebTiledLayer: "web-tile", OpenStreetMap: "open-street-map", CSV: "csv",
    GeoJSON: "geojson", ArcGISTiledElevationServiceLayer: "elevation", Voxel: "voxel",
  };
  const LAYER_TYPE = Object.fromEntries(Object.entries(TYPE_OF).map(([k, v]) => [v, k]));
  // A layer of oriented imagery is a layer of points, where its cameras stand (ADR-375); it is written back as what it is.
  TYPE_OF.OrientedImageryLayer = "feature";
  /** The kinds drawn as 3D objects from a tileset (I3S or 3D Tiles). */
  const TILED_3D = new Set(["scene", "building-scene", "point-cloud", "integrated-mesh", "integrated-mesh-3dtiles", "gaussian-splat", "voxel"]);

  /** A spatial reference with the two questions callers ask of one. */
  function reference(sr) {
    const wkid = sr ? (sr.latestWkid || sr.wkid) : 4326;
    return { wkid, latestWkid: wkid, isGeographic: wkid === 4326 || wkid === 4490 || wkid === 4258 || (wkid >= 4000 && wkid < 5000),
      isWebMercator: wkid === 3857 || wkid === 102100 || wkid === 102113, isWGS84: wkid === 4326, wkt: sr && sr.wkt };
  }

  /** An extent with `clone()` and `expand()`, as callers of the SDK's had. */
  function extent(e) {
    if (!e || !Number.isFinite(Number(e.xmin))) return null;
    const box = { xmin: Number(e.xmin), ymin: Number(e.ymin), xmax: Number(e.xmax), ymax: Number(e.ymax),
      zmin: e.zmin, zmax: e.zmax, spatialReference: reference(e.spatialReference) };
    Object.defineProperties(box, {
      clone: { value: () => extent(copy(box)) },
      expand: { value: f => { const cx = (box.xmin + box.xmax) / 2; const cy = (box.ymin + box.ymax) / 2;
        const w = (box.xmax - box.xmin) * f / 2; const h = (box.ymax - box.ymin) * f / 2;
        return extent({ ...box, xmin: cx - w, xmax: cx + w, ymin: cy - h, ymax: cy + h }); } },
      toJSON: { value: () => ({ xmin: box.xmin, ymin: box.ymin, xmax: box.xmax, ymax: box.ymax, spatialReference: { wkid: box.spatialReference.wkid } }) },
    });
    return box;
  }

  /** Degrees from Web Mercator metres. */
  function lonLat(x, y) {
    return [x / 6378137 * 180 / Math.PI, (2 * Math.atan(Math.exp(y / 6378137)) - Math.PI / 2) * 180 / Math.PI];
  }
  function mercator(lon, lat) {
    const x = lon * Math.PI / 180 * 6378137;
    const y = Math.log(Math.tan(Math.PI / 4 + Math.max(-85.05, Math.min(85.05, lat)) * Math.PI / 360)) * 6378137;
    return [x, y];
  }
  /** An extent in degrees [west, south, east, north], or null when its system is not one this can convert. */
  function degreesOf(e) {
    if (!e) return null;
    const sr = reference(e.spatialReference);
    if (sr.isWebMercator) { const [w, s] = lonLat(e.xmin, e.ymin); const [ea, n] = lonLat(e.xmax, e.ymax); return [w, s, ea, n]; }
    if (sr.isGeographic) return [e.xmin, e.ymin, e.xmax, e.ymax];
    return null;
  }

  /** REST field types → the short names Scene Viewer's code tests (`"oid"`, `"small-integer"`, …). */
  const FIELD_TYPE = {
    esriFieldTypeOID: "oid", esriFieldTypeGlobalID: "global-id", esriFieldTypeGUID: "guid", esriFieldTypeString: "string",
    esriFieldTypeSmallInteger: "small-integer", esriFieldTypeInteger: "integer", esriFieldTypeBigInteger: "big-integer",
    esriFieldTypeSingle: "single", esriFieldTypeDouble: "double", esriFieldTypeDate: "date", esriFieldTypeDateOnly: "date-only",
    esriFieldTypeTimeOnly: "time-only", esriFieldTypeTimestampOffset: "timestamp-offset", esriFieldTypeGeometry: "geometry",
    esriFieldTypeBlob: "blob", esriFieldTypeRaster: "raster", esriFieldTypeXML: "xml", esriFieldTypeLong: "long",
  };
  const REST_FIELD_TYPE = Object.fromEntries(Object.entries(FIELD_TYPE).map(([k, v]) => [v, k]));
  function fieldOf(f) {
    return { ...f, type: FIELD_TYPE[f.type] || f.type || "string", restType: f.type, alias: f.alias || f.name };
  }

  /** A colour as `#rrggbb`, from an array, a CSS colour or an object with r, g, b. */
  function hex(c) {
    if (!c) return null;
    if (typeof c === "string") {
      if (/^#[0-9a-f]{6}$/i.test(c)) return c.toLowerCase();
      if (/^#[0-9a-f]{3}$/i.test(c)) return "#" + c.slice(1).split("").map(x => x + x).join("").toLowerCase();
      const named = { white: "#ffffff", black: "#000000", red: "#ff0000", green: "#008000", blue: "#0000ff", gray: "#808080", grey: "#808080" };
      return named[c.toLowerCase()] || null;
    }
    const arr = Array.isArray(c) ? c : [c.r, c.g, c.b];
    return "#" + arr.slice(0, 3).map(v => Math.max(0, Math.min(255, Math.round(Number(v) || 0))).toString(16).padStart(2, "0")).join("");
  }
  /** A colour as Web Scene JSON keeps one: [r, g, b, a] with a in 0–255. A CSS colour or an [r, g, b, 0–1] array is read too. */
  function rgbaJson(c, alpha) {
    if (c === null || c === undefined) return c;
    if (Array.isArray(c)) {
      // An alpha of 1 or less is the SDK's 0–1; above it, the document's 0–255.
      const a = c.length > 3 ? (c[3] <= 1 ? Math.round(c[3] * 255) : c[3]) : 255;
      return [c[0], c[1], c[2], alpha !== undefined ? alpha : a];
    }
    const h = hex(c);
    if (!h) return [128, 128, 128, 255];
    return [parseInt(h.slice(1, 3), 16), parseInt(h.slice(3, 5), 16), parseInt(h.slice(5, 7), 16), alpha !== undefined ? alpha : 255];
  }

  const SYMBOL_TYPE = { "point-3d": "PointSymbol3D", "line-3d": "LineSymbol3D", "polygon-3d": "PolygonSymbol3D", "mesh-3d": "MeshSymbol3D",
    "simple-marker": "esriSMS", "simple-line": "esriSLS", "simple-fill": "esriSFS", "picture-marker": "esriPMS" };
  const SYMBOL_LAYER_TYPE = { icon: "Icon", object: "Object", extrude: "Extrude", fill: "Fill", line: "Line", path: "Path", text: "Text", water: "Water" };
  const RENDERER_TYPE = { simple: "simple", "unique-value": "uniqueValue", "class-breaks": "classBreaks",
    "point-cloud-rgb": "pointCloudRGBRenderer", "point-cloud-unique-value": "pointCloudUniqueValueRenderer",
    "point-cloud-stretch": "pointCloudStretchRenderer", "point-cloud-class-breaks": "pointCloudClassBreaksRenderer" };

  /** A symbol as Web Scene JSON keeps it, from either that JSON or the SDK's own short form. */
  function symbolJson(sym) {
    if (!sym || typeof sym !== "object") return sym;
    const out = copy(sym);
    out.type = SYMBOL_TYPE[out.type] || out.type;
    if (Array.isArray(out.symbolLayers)) {
      out.symbolLayers = out.symbolLayers.map(l => {
        const o = { ...l, type: SYMBOL_LAYER_TYPE[l.type] || l.type };
        if (o.material) o.material = { ...o.material, color: o.material.color === undefined ? undefined : rgbaJson(o.material.color) };
        if (o.outline) o.outline = { ...o.outline, color: o.outline.color === undefined ? undefined : rgbaJson(o.outline.color) };
        if (o.edges) o.edges = { ...o.edges, color: o.edges.color === undefined ? undefined : rgbaJson(o.edges.color) };
        return o;
      });
    } else if (/^esri/.test(out.type)) {
      if (out.color !== undefined) out.color = rgbaJson(out.color);
      if (out.outline && out.outline.color !== undefined) out.outline = { ...out.outline, color: rgbaJson(out.outline.color) };
    }
    return out;
  }

  /**
   * A renderer as Web Scene JSON keeps it. Scene Viewer's code writes the SDK's short form (`unique-value`, `point-3d`,
   * colours as CSS strings, `visualVariables` of type `size` and `color`); the document wants the long one, which ArcGIS
   * Pro and the SDK read, so the short form is turned into it here, once, as it is set.
   */
  function rendererJson(r) {
    if (!r || typeof r !== "object") return r || null;
    if (r.toJSON && typeof r.toJSON === "function" && !r.__plain) r = r.toJSON();
    const out = copy(r);
    out.type = RENDERER_TYPE[out.type] || out.type;
    if (out.symbol) out.symbol = symbolJson(out.symbol);
    if (out.defaultSymbol) out.defaultSymbol = symbolJson(out.defaultSymbol);
    if (out.type === "uniqueValue") {
      if (out.field && !out.field1) { out.field1 = out.field; delete out.field; }
      out.uniqueValueInfos = (out.uniqueValueInfos || []).map(i => ({ ...i, value: i.value === undefined ? i.value : String(i.value), symbol: symbolJson(i.symbol) }));
    }
    if (out.type === "classBreaks") {
      const infos = out.classBreakInfos || [];
      if (infos.length && out.minValue === undefined) out.minValue = infos[0].minValue ?? infos[0].classMinValue;
      out.classBreakInfos = infos.map(i => {
        const o = { ...i, symbol: symbolJson(i.symbol) };
        if (o.maxValue !== undefined && o.classMaxValue === undefined) { o.classMaxValue = o.maxValue; }
        if (o.minValue !== undefined && o.classMinValue === undefined) { o.classMinValue = o.minValue; }
        delete o.maxValue; delete o.minValue;
        return o;
      });
    }
    if (Array.isArray(out.visualVariables)) {
      out.visualVariables = out.visualVariables.map(v => {
        const o = { ...v, type: v.type === "size" ? "sizeInfo" : v.type === "color" ? "colorInfo" : v.type === "opacity" ? "transparencyInfo" : v.type === "rotation" ? "rotationInfo" : v.type };
        if (Array.isArray(o.stops)) o.stops = o.stops.map(st => ({ ...st, color: st.color === undefined ? undefined : rgbaJson(st.color) }));
        if (o.valueUnit === undefined) delete o.valueUnit;
        if (o.valueExpression === undefined) delete o.valueExpression;
        return o;
      });
    }
    if (Array.isArray(out.colorUniqueValueInfos)) out.colorUniqueValueInfos = out.colorUniqueValueInfos.map(i => ({ ...i, color: rgbaJson(i.color) }));
    if (Array.isArray(out.stops)) out.stops = out.stops.map(st => ({ ...st, color: rgbaJson(st.color) }));
    return out;
  }

  /** A pop-up as Web Scene JSON's `popupInfo`, from it or from the SDK's PopupTemplate options. */
  function popupJson(t) {
    if (!t || typeof t !== "object") return t || null;
    const out = copy(t);
    if (Array.isArray(out.content) && !out.popupElements) {
      out.popupElements = out.content.map(c => (c.type === "fields" ? { type: "fields", fieldInfos: c.fieldInfos } : c));
    }
    delete out.content;
    delete out.outFields;
    return out;
  }

  const LAYER_PROPS = ["title", "visible", "opacity", "renderer", "popupTemplate", "popupEnabled", "elevationInfo",
    "definitionExpression", "labelingInfo", "labelsVisible", "listMode", "minScale", "maxScale", "screenSizePerspectiveEnabled", "timeExtent",
    "rasterFunction", "mosaicRule"];

  /**
   * One operational layer. Constructed from Web Scene JSON (`Layer.fromJSON`) or from a service (`Layer.fromUrl`); the
   * JSON it was read from is kept, so what this viewer does not understand is written back as it came (`toJSON`).
   */
  class Layer extends Watchable {
    constructor(props = {}) {
      super();
      this.id = props.id || newId();
      this.type = props.type || "feature";
      this.url = props.url || null;
      this.itemId = props.itemId || null;
      this._json = props.json || {};
      this.layers = this.type === "group" ? new Collection(props.layers || []) : null;
      if (this.layers) {
        for (const child of this.layers) child.parent = this;
        this.layers.on("change", ({ added }) => { for (const child of added) child.parent = this; });
      }
      this.visibilityMode = props.visibilityMode || (props.json && props.json.visibilityMode) || "independent";
      this.rasterFunction = props.rasterFunction || null;
      // An image service's mosaic rule — which of its rasters are drawn, and how — as its REST API writes one.
      this.mosaicRule = props.mosaicRule || null;
      this.customParameters = props.customParameters || null;
      this.loaded = false;
      this.loadStatus = "not-loaded";
      this.loadError = null;
      this.fields = [];
      this.title = props.title || "";
      this.visible = props.visible !== false;
      this.opacity = props.opacity === undefined ? 1 : Number(props.opacity);
      this.renderer = props.renderer || null;
      this.popupTemplate = props.popupTemplate || null;
      this.popupEnabled = props.popupEnabled !== false;
      this.elevationInfo = props.elevationInfo || null;
      this.definitionExpression = props.definitionExpression || "";
      this.labelingInfo = props.labelingInfo || null;
      this.labelsVisible = props.labelsVisible !== false;
      this.listMode = props.listMode || "show";
      this.templateUrl = props.templateUrl || null;
      this.parent = null;
    }

    /** Reads the service document: extent, system, geometry, fields, capabilities, time, and the default look. */
    /** The style document a vector tile layer was read with. */
    get styleUrl() { return (this._json && this._json.styleUrl) || null; }
    /** The properties of a layer of oriented imagery — the layer's own, with what the scene's document says over them — or null. */
    get orientedImagery() {
      const own = window.GraticulaOriented ? window.GraticulaOriented.saidOf(this.serviceDocument) : ((this.serviceDocument || {}).orientedImageryInfo || {}).orientedImageryProperties, said = (this._json || {}).orientedImageryProperties;
      return this.type === "feature" && (own || said || (this._json || {}).layerType === "OrientedImageryLayer") ? { ...(own || {}), ...(said || {}) } : null;
    }
    get layerId() { const m = /\/(\d+)\/?$/.exec(this.url || ""); return m ? Number(m[1]) : undefined; }
    get parsedUrl() { return this.url ? { path: this.url.replace(/[?#].*$/, "") } : null; }

    async load() {
      if (this.loaded || !this.url || this.type === "group" || this.type === "web-tile" || this.type === "open-street-map") { this.loaded = true; this.loadStatus = "loaded"; return this; }
      if (this._loading) return this._loading;
      this.loadStatus = "loading";
      this._loading = (async () => {
        let doc;
        if (this.type === "csv" || this.type === "geojson") {
          // A file, not a service: its fields and its extent are read from the data itself.
          const data = this.type === "geojson" ? await readJson(this.url) : await csvToGeoJson(this);
          this._data = data;
          const first = (data.features || [])[0] || {};
          const props = first.properties || {};
          this.fields = [{ name: "__OBJECTID", alias: "OBJECTID", type: "oid" }, ...Object.keys(props).map(k => ({ name: k, alias: k,
            type: (data.features || []).every(f => f.properties && (f.properties[k] === null || f.properties[k] === "" || Number.isFinite(Number(f.properties[k])))) ? "double" : "string" }))];
          this.objectIdField = "__OBJECTID";
          const g = first.geometry && first.geometry.type;
          this.geometryType = /Point/.test(g || "Point") ? "point" : /LineString/.test(g) ? "polyline" : "polygon";
          let box = [Infinity, Infinity, -Infinity, -Infinity];
          const walk = c => { if (typeof c[0] === "number") { box = [Math.min(box[0], c[0]), Math.min(box[1], c[1]), Math.max(box[2], c[0]), Math.max(box[3], c[1])]; } else c.forEach(walk); };
          for (const f of data.features || []) if (f.geometry && f.geometry.coordinates) walk(f.geometry.coordinates);
          if (Number.isFinite(box[0])) this.fullExtent = extent({ xmin: box[0], ymin: box[1], xmax: box[2], ymax: box[3], spatialReference: { wkid: 4326 } });
          this.spatialReference = reference({ wkid: 4326 });
          this.capabilities = { operations: { supportsEditing: false, supportsQuery: true } };
          if (!this.title) this.title = this.type === "csv" ? "CSV" : "GeoJSON";
          this.loaded = true;
          this.loadStatus = "loaded";
          return this;
        }
        if (this.type === "integrated-mesh-3dtiles" || this.type === "gaussian-splat") {
          doc = await readJson(this.url);
          const box = doc.root && doc.root.boundingVolume && doc.root.boundingVolume.region;
          if (box) this.fullExtent = extent({ xmin: box[0] * 180 / Math.PI, ymin: box[1] * 180 / Math.PI, xmax: box[2] * 180 / Math.PI, ymax: box[3] * 180 / Math.PI, spatialReference: { wkid: 4326 } });
          this.spatialReference = reference({ wkid: 4326 });
        } else {
          doc = await readJson(withF(this.url));
          const store = doc.store || {};
          this.fullExtent = extent(doc.extent || doc.fullExtent || store.extent || doc.initialExtent);
          if (this.fullExtent && !doc.extent && !doc.fullExtent && store.extent && !store.extent.spatialReference) {
            this.fullExtent.spatialReference = reference(doc.spatialReference);
          }
          this.spatialReference = reference(doc.spatialReference || (doc.extent || doc.fullExtent || {}).spatialReference);
        }
        this.serviceDocument = doc;
        this.fields = (doc.fields || []).map(fieldOf);
        this.objectIdField = doc.objectIdField || (this.fields.find(f => f.type === "oid") || {}).name || "objectid";
        this.displayField = doc.displayField || null;
        this.geometryType = ({ esriGeometryPoint: "point", esriGeometryMultipoint: "multipoint", esriGeometryPolyline: "polyline",
          esriGeometryPolygon: "polygon", esriGeometryMultiPatch: "mesh" })[doc.geometryType] || (doc.layerType === "Point" ? "point" : doc.geometryType || null);
        this.hasZ = !!doc.hasZ;
        const ops = String(doc.capabilities || "");
        this.capabilities = { operations: { supportsEditing: /Editing|Create|Update|Delete/i.test(ops), supportsQuery: /Query/i.test(ops) || !ops } };
        if (doc.timeInfo && Array.isArray(doc.timeInfo.timeExtent)) {
          const [a, b] = doc.timeInfo.timeExtent;
          this.timeInfo = { ...doc.timeInfo, fullTimeExtent: { start: new Date(a), end: new Date(b) } };
        }
        if (!this.renderer && doc.drawingInfo && doc.drawingInfo.renderer) this.renderer = copy(doc.drawingInfo.renderer);
        if (!this.labelingInfo && doc.drawingInfo && doc.drawingInfo.labelingInfo) this.labelingInfo = copy(doc.drawingInfo.labelingInfo);
        if (!this.minScale && doc.minScale) this.minScale = doc.minScale;
        if (!this.maxScale && doc.maxScale) this.maxScale = doc.maxScale;
        if (!this.title) this.title = doc.name || doc.serviceName || (doc.asset && doc.asset.extras && doc.asset.extras.name) || "Layer";
        // An I3S service's layer: scene layer kinds from its own layerType.
        if (this.type === "scene" && doc.layerType) {
          this.type = ({ "3DObject": "scene", Point: "scene", IntegratedMesh: "integrated-mesh", PointCloud: "point-cloud", Building: "building-scene" })[doc.layerType] || "scene";
          if (doc.layerType === "Point") this.geometryType = "point";
        }
        // A scene layer's item, and the feature layer it was made from, as the SDK finds them: the item from the service's
        // serviceItemId, the feature layer from the item's Service2Service relationship, asked in reverse. The id stands on
        // the service's document and not on its layer's, so a layer opened by `…/SceneServer/layers/0` asks for that. Not awaited:
        // a scene layer draws whether or not its origin is known, and an editor that needs it watches for it.
        if (this.type === "scene" && !this.associatedLayer) {
          const itemId = doc.serviceItemId || (this.portalItem && this.portalItem.id);
          this._findAssociated(itemId).catch(() => {});
        }
        // An elevation service's surface is its name; an image service says it is one.
        if (this.type === "elevation" && !doc.name && doc.serviceDescription) this.title = this.title || doc.serviceDescription;
        this.loaded = true;
        this.loadStatus = "loaded";
        return this;
      })();
      try { return await this._loading; } catch (e) { this._loading = null; this.loadStatus = "failed"; this.loadError = e; throw e; }
    }

    // ---- queries, for a feature layer (a service's, or a CSV or GeoJSON file's) -----------------------------------

    /** The address queries go to: the layer's own, with its id. */
    async _findAssociated(itemId) {
      if (!itemId) {
        const service = /^(.*\/SceneServer)\/layers\/\d+\/?$/i.exec(String(this.url || "").split("?")[0]);
        if (!service) return;
        itemId = (await (await fetchFor(`${service[1]}?f=json`)).json()).serviceItemId;
        if (!itemId) return;
      }
      if (!this.portalItem) this.portalItem = { id: itemId };
      const origin = new URL(String(this.url), location.href).origin;
      const response = await fetchFor(`${origin}/sharing/rest/content/items/${encodeURIComponent(itemId)}/relatedItems?relationshipType=Service2Service&direction=reverse&f=json`);
      const answer = await response.json();
      const item = (answer.relatedItems || []).find(i => i.type === "Feature Service" && i.url);
      if (!item) return;
      const url = String(item.url).replace(/\/+$/, "");
      const layer = new Layer({ type: "feature", url: /\/FeatureServer$/i.test(url) ? `${url}/0` : url });
      await layer.load();
      this.associatedLayer = layer;
    }

    get queryUrl() {
      const url = String(this.url || "").replace(/\/+$/, "");
      return /\/FeatureServer$/i.test(url) ? `${url}/0` : url;
    }

    /**
     * Edits the layer's features, as the SDK's FeatureLayer.applyEdits does: `addFeatures`, `updateFeatures` and
     * `deleteFeatures` of `{ geometry, attributes }` in ArcGIS JSON (deletes may be object ids, or `{ objectId }`), answered with
     * `addFeatureResults`, `updateFeatureResults` and `deleteFeatureResults`. A refused edit rejects with the layer's reason.
     */
    async applyEdits({ addFeatures = [], updateFeatures = [], deleteFeatures = [] } = {}) {
      // A shape in the layer's own reference, as `_spatial` sends one: the server moves no geometry it is given.
      const placed = g => { const own = g && inReference(geometry(g), this.spatialReference); return own ? own.toJSON() : g || undefined; };
      const plain = f => ({ geometry: placed(f.geometry), attributes: f.attributes || {} });
      const body = { f: "json" };
      if (addFeatures.length) body.adds = JSON.stringify(addFeatures.map(plain));
      if (updateFeatures.length) body.updates = JSON.stringify(updateFeatures.map(plain));
      if (deleteFeatures.length) body.deletes = JSON.stringify(deleteFeatures.map(d => (typeof d !== "object" ? d : d.objectId ?? d.attributes[this.objectIdField])));
      const response = await fetchFor(`${this.queryUrl}/applyEdits`, { method: "POST", body: new URLSearchParams(body), headers: { "Content-Type": "application/x-www-form-urlencoded" } });
      const answer = await response.json().catch(() => ({}));
      if (!response.ok || answer.error) throw new Error((answer.error && answer.error.message) || `the layer answered ${response.status}`);
      const out = { addFeatureResults: answer.addResults || [], updateFeatureResults: answer.updateResults || [], deleteFeatureResults: answer.deleteResults || [] };
      const refused = [...out.addFeatureResults, ...out.updateFeatureResults, ...out.deleteFeatureResults].find(r => r && r.success === false);
      if (refused) throw new Error((refused.error && refused.error.description) || "the layer refused the edit");
      // As the SDK's layer does: whoever draws or lists the layer hears that its features changed.
      this.emit("edits", { layer: this, addedFeatures: out.addFeatureResults, updatedFeatures: out.updateFeatureResults, deletedFeatures: out.deleteFeatureResults });
      return out;
    }

    _where(where) {
      const own = this.definitionExpression;
      if (where && own) return `(${where}) AND (${own})`;
      return where || own || "1=1";
    }

    /** Asks the layer's query operation; a CSV or GeoJSON file is filtered here, by its object ids only. */
    async _query(params) {
      if (this.type === "csv" || this.type === "geojson") {
        await this.load();
        const all = (this._data.features || []).map((f, i) => ({ attributes: { __OBJECTID: i + 1, ...(f.properties || {}) }, geometry: f.geometry }));
        return { features: params.objectIds ? all.filter(f => String(params.objectIds).split(",").map(Number).includes(f.attributes.__OBJECTID)) : all };
      }
      const form = new URLSearchParams({ f: "json", ...params });
      const response = await fetchFor(`${this.queryUrl}/query`, { method: "POST", body: form, headers: { "Content-Type": "application/x-www-form-urlencoded" } });
      const body = await response.json().catch(() => ({}));
      if (!response.ok || body.error) {
        const e = new Error((body.error && body.error.message) || `the layer answered ${response.status}`);
        e.details = { messages: (body.error && body.error.details) || [] };
        throw e;
      }
      return body;
    }

    /**
     * A query's place, as the layer's query takes it: `geometry` (any shape `geometry()` reads), `spatialRelationship`
     * (`intersects`, `contains`, `within`, …), and `distance` in `units` around it.
     */
    _spatial(q) {
      // In the layer's own reference where the two are degrees and Web Mercator, as the SDK projected a query's shape:
      // this server does not reproject a shape it is given (it answers 400), and any other pair is sent as it is.
      const g = inReference(geometry(q.geometry), this.spatialReference);
      if (!g) return {};
      const REL = { intersects: "esriSpatialRelIntersects", contains: "esriSpatialRelContains", within: "esriSpatialRelWithin", crosses: "esriSpatialRelCrosses",
        touches: "esriSpatialRelTouches", overlaps: "esriSpatialRelOverlaps", "envelope-intersects": "esriSpatialRelEnvelopeIntersects" };
      const UNIT = { meters: "esriSRUnit_Meter", kilometers: "esriSRUnit_Kilometer", feet: "esriSRUnit_Foot", miles: "esriSRUnit_StatuteMile", "us-nautical-miles": "esriSRUnit_NauticalMile" };
      const TYPE = { point: "esriGeometryPoint", multipoint: "esriGeometryMultipoint", polyline: "esriGeometryPolyline", polygon: "esriGeometryPolygon", extent: "esriGeometryEnvelope" };
      const out = { geometry: JSON.stringify(g.toJSON()), geometryType: TYPE[g.type], inSR: String(g.spatialReference.wkid), spatialRel: REL[q.spatialRelationship] || "esriSpatialRelIntersects" };
      if (Number(q.distance) > 0) { out.distance = String(q.distance); out.units = UNIT[q.units] || "esriSRUnit_Meter"; }
      return out;
    }

    async queryFeatureCount(q = {}) {
      if (this.type === "csv" || this.type === "geojson") return (await this._query({})).features.length;
      const body = await this._query({ where: this._where(q.where), returnCountOnly: "true", ...this._spatial(q) });
      return Number(body.count) || 0;
    }

    /** The object ids a query matches, as the SDK's `queryObjectIds`. */
    async queryObjectIds(q = {}) {
      if (this.type === "csv" || this.type === "geojson") return (await this._query({})).features.map(f => f.attributes.__OBJECTID);
      const body = await this._query({ where: this._where(q.where), returnIdsOnly: "true", ...this._spatial(q) });
      return body.objectIds || [];
    }

    /** Features with `attributes`, `geometry`, `layer` and `getObjectId()`, as Scene Viewer's code reads them. */
    async queryFeatures(q = {}) {
      const outSR = String((q.outSpatialReference && (q.outSpatialReference.latestWkid || q.outSpatialReference.wkid)) || 4326);
      const params = { where: this._where(q.where), outFields: (q.outFields || ["*"]).join(","), returnGeometry: String(!!q.returnGeometry), outSR, ...this._spatial(q) };
      if (q.objectIds) params.objectIds = q.objectIds.join(",");
      if (q.num) params.resultRecordCount = String(q.num);
      if (q.orderByFields) params.orderByFields = q.orderByFields.join(",");
      const body = await this._query(params);
      const oid = this.objectIdField;
      const sr = body.spatialReference || { wkid: Number(outSR) };
      const features = (body.features || []).map(f => ({ attributes: f.attributes || {}, geometry: f.geometry ? geometry({ ...f.geometry, spatialReference: f.geometry.spatialReference || sr }) : null, layer: this,
        getObjectId: () => (f.attributes || {})[oid], getAttribute: k => (f.attributes || {})[k] }));
      return { features, exceededTransferLimit: !!body.exceededTransferLimit };
    }

    /** Waits for the layer to load, as the SDK's `when()`. */
    when(ok, fail) { const p = this.load(); return ok || fail ? p.then(() => (ok ? ok(this) : this), fail) : p; }

    /** Statistics of a field, from the layer's query (outStatistics) or, for a scene layer, from its cached statistics. */
    async queryStatistics(field, kinds = ["min", "max", "avg", "count"]) {
      if (this.type === "csv" || this.type === "geojson") {
        const values = (await this._query({})).features.map(f => Number(f.attributes[field])).filter(Number.isFinite);
        return { min: Math.min(...values), max: Math.max(...values), avg: values.reduce((a, b) => a + b, 0) / (values.length || 1), count: values.length };
      }
      const outStatistics = kinds.map(k => ({ statisticType: k, onStatisticField: field, outStatisticFieldName: `s_${k}` }));
      const body = await this._query({ where: this._where(), outStatistics: JSON.stringify(outStatistics) });
      const a = ((body.features || [])[0] || {}).attributes || {};
      const pick = k => { const key = Object.keys(a).find(n => n.toLowerCase() === `s_${k}`); return key ? Number(a[key]) : NaN; };
      return { min: pick("min"), max: pick("max"), avg: pick("avg"), count: pick("count") };
    }

    /** A scene layer's statistics for a field (I3S `statisticsInfo`), as `{ stats: { min, max, … } }`, or null. */
    async queryCachedStatistics(field) {
      const doc = this.serviceDocument || {};
      const info = (doc.statisticsInfo || []).find(s => s.name === field || s.key === field);
      if (!info) return null;
      const body = await readJson(new URL(info.href, this.url.replace(/\/?$/, "/")).href);
      return body && body.stats ? body : null;
    }

    clone() {
      const l = Layer.fromJSON(this.toJSON());
      l.loaded = false;
      return l;
    }

    /** The layer as a Web Scene operational layer: what was read, with what this viewer changes written over it. */
    toJSON() {
      const out = copy(this._json) || {};
      out.id = this.id;
      out.layerType = this.orientedImagery ? "OrientedImageryLayer" : LAYER_TYPE[this.type] || out.layerType;
      out.title = this.title;
      if (this.url) out.url = this.url; else delete out.url;
      if (this.itemId) out.itemId = this.itemId;
      out.visibility = this.visible;
      out.opacity = this.opacity;
      if (this.templateUrl) out.templateUrl = this.templateUrl;
      if (this.listMode && this.listMode !== "show") out.listMode = this.listMode;
      if (this.type === "group") { out.layers = this.layers.map(l => l.toJSON()); out.visibilityMode = this.visibilityMode; return out; }
      if (this.rasterFunction) out.renderingRule = { rasterFunction: this.rasterFunction.functionName, rasterFunctionArguments: this.rasterFunction.functionArguments || {} };
      const def = out.layerDefinition || {};
      const drawing = { ...(def.drawingInfo || {}) };
      if (this.renderer) drawing.renderer = copy(this.renderer);
      if (this.labelingInfo) drawing.labelingInfo = copy(this.labelingInfo);
      if (Object.keys(drawing).length) def.drawingInfo = drawing;
      if (this.definitionExpression) def.definitionExpression = this.definitionExpression; else delete def.definitionExpression;
      if (this.minScale) def.minScale = this.minScale;
      if (this.maxScale) def.maxScale = this.maxScale;
      if (Object.keys(def).length) out.layerDefinition = def;
      if (this.elevationInfo) out.elevationInfo = copy(this.elevationInfo); else delete out.elevationInfo;
      if (this.popupTemplate) out.popupInfo = copy(this.popupTemplate);
      out.disablePopup = !this.popupEnabled || undefined;
      if (this.type === "feature" || this.type === "csv" || this.type === "geojson") out.showLabels = this.labelsVisible;
      return out;
    }

    /** A layer from a Web Scene operational layer. */
    static fromJSON(json) {
      const type = TYPE_OF[json.layerType] || (json.layerType ? String(json.layerType).toLowerCase() : "feature");
      const def = json.layerDefinition || {};
      const drawing = def.drawingInfo || {};
      const layer = new Layer({
        id: json.id, type, url: json.url || null, itemId: json.itemId || null, json: copy(json), title: json.title,
        visible: json.visibility !== false, opacity: json.opacity, renderer: copy(drawing.renderer),
        popupTemplate: copy(json.popupInfo), popupEnabled: !json.disablePopup, elevationInfo: copy(json.elevationInfo),
        definitionExpression: def.definitionExpression, labelingInfo: copy(drawing.labelingInfo),
        labelsVisible: json.showLabels !== false, listMode: json.listMode, templateUrl: json.templateUrl,
        layers: type === "group" ? (json.layers || []).map(Layer.fromJSON) : undefined,
        visibilityMode: json.visibilityMode,
        rasterFunction: json.renderingRule && json.renderingRule.rasterFunction
          ? { functionName: json.renderingRule.rasterFunction, functionArguments: json.renderingRule.rasterFunctionArguments || {} } : null,
      });
      if (layer.layers) for (const child of layer.layers) child.parent = layer;
      if (def.minScale) layer.minScale = def.minScale;
      if (def.maxScale) layer.maxScale = def.maxScale;
      return layer;
    }

    /**
     * A layer from a service address: SceneServer, FeatureServer (layer or service), ImageServer, MapServer,
     * VectorTileServer, a 3D Tiles tileset, or a 3DTilesServer.
     */
    static async fromUrl(url, title = "") {
      const clean = String(url).replace(/\/+$/, "");
      let type = null;
      let at = clean;
      if (/\/3DTilesServer(\/tileset\.json)?$|\/tileset\.json$/i.test(clean)) {
        type = "integrated-mesh-3dtiles";
        if (!/tileset\.json$/i.test(clean)) at = clean + "/tileset.json";
      } else if (/\/SceneServer$/i.test(clean)) {
        const doc = await readJson(withF(clean));
        const first = (doc.layers || [])[0];
        if (!first) throw new Error("the scene service has no layer");
        at = `${clean}/layers/${first.id ?? 0}`;
        type = "scene";
      } else if (/\/SceneServer\/layers\/\d+$/i.test(clean)) {
        type = "scene";
      } else if (/\/FeatureServer$/i.test(clean)) {
        const doc = await readJson(withF(clean));
        const first = (doc.layers || [])[0];
        if (!first) throw new Error("the feature service has no layer");
        at = `${clean}/${first.id ?? 0}`;
        type = "feature";
      } else if (/\/FeatureServer\/\d+$/i.test(clean) || /\/MapServer\/\d+$/i.test(clean)) {
        type = "feature";
      } else if (/\/ImageServer$/i.test(clean)) {
        type = "imagery";
      } else if (/\/MapServer$/i.test(clean)) {
        type = "map-image";
      } else if (/\/VectorTileServer$/i.test(clean)) {
        type = "vector-tile";
      } else {
        throw new Error("this address is not a service this viewer reads");
      }
      const layer = new Layer({ type, url: at, title });
      await layer.load();
      if (title) layer.title = title;
      return layer;
    }

    /** A layer from a portal item: its service, and the item's title and own look where the item keeps one. */
    static async fromItem(itemId, portalUrl) {
      const item = await readJson(withF(`${portalUrl}/sharing/rest/content/items/${encodeURIComponent(itemId)}`));
      if (!item.url) throw new Error("the item has no service address");
      const layer = await Layer.fromUrl(item.url, item.title || "");
      layer.itemId = itemId;
      return layer;
    }
  }
  Layer.normalise = { renderer: v => rendererJson(v), popupTemplate: v => popupJson(v) };
  watched(Layer, LAYER_PROPS);

  // ----------------------------------------------------------------------------- the scene document

  /**
   * A web scene. Its layers, basemap and ground are objects of this file; everything else it was read with is kept and
   * written back (`toJSON`).
   */
  class WebScene extends Watchable {
    constructor(props = {}) {
      super();
      this._json = props.json || { version: "1.33" };
      this.portalItem = props.portalItem || null;
      this.layers = new Collection(props.layers || []);
      this.basemap = props.basemap || null;
      this.ground = { opacity: 1, navigationConstraint: { type: "stay-above" }, surfaceColor: null, ...(props.ground || {}) };
      if (!(this.ground.layers instanceof Collection)) this.ground.layers = new Collection(this.ground.layers || []);
      this.presentation = { slides: new Collection(props.slides || []) };
      this.initialViewProperties = { viewingMode: "global", spatialReference: { wkid: 3857 }, viewpoint: null, environment: {}, ...(props.initialViewProperties || {}) };
      this.clippingEnabled = !!props.clippingEnabled;
      this.clippingArea = props.clippingArea || null;
    }

    get allLayers() {
      const out = [];
      const walk = list => { for (const l of list) { out.push(l); if (l.layers) walk(l.layers); } };
      walk(this.layers);
      return new Collection(out);
    }

    add(layer, index) { return this.layers.add(layer, index); }
    addMany(list) { this.layers.addMany(list); }
    remove(layer) { return this.layers.remove(layer); }

    /** Reads the document of the portal item this scene was made for. */
    async load(portalUrl) {
      if (!this.portalItem || this._loaded) return this;
      const id = this.portalItem.id;
      const base = (portalUrl || this.portalItem.portalUrl || (this.portalItem.portal && this.portalItem.portal.url) || location.origin).replace(/\/+$/, "");
      const item = await readJson(withF(`${base}/sharing/rest/content/items/${encodeURIComponent(id)}`));
      const data = await readJson(withF(`${base}/sharing/rest/content/items/${encodeURIComponent(id)}/data`));
      this.portalItem = { ...item, id, portalUrl: base };
      this._read(data || {});
      this._loaded = true;
      return this;
    }

    _read(data) {
      this._json = copy(data);
      this.layers.removeAll();
      this.layers.addMany((data.operationalLayers || []).map(Layer.fromJSON));
      this.basemap = data.baseMap ? Basemap.fromJSON(data.baseMap) : null;
      const ground = data.ground || {};
      this.ground = {
        layers: new Collection((ground.layers || []).map(Layer.fromJSON)),
        opacity: ground.transparency !== undefined ? 1 - ground.transparency / 100 : 1,
        navigationConstraint: ground.navigationConstraint || { type: "stay-above" },
        surfaceColor: ground.surfaceColor || null,
      };
      const init = data.initialState || {};
      this.initialViewProperties = {
        viewingMode: data.viewingMode || "global",
        spatialReference: data.spatialReference || { wkid: 3857 },
        viewpoint: init.viewpoint ? copy(init.viewpoint) : null,
        environment: copy(init.environment) || {},
      };
      this.presentation.slides.removeAll();
      this.presentation.slides.addMany(((data.presentation || {}).slides || []).map(s => Slide.fromJSON(s)));
      this.clippingEnabled = !!(data.clippingArea && data.clippingArea.clip);
      this.clippingArea = data.clippingArea && data.clippingArea.geometry ? extent(data.clippingArea.geometry) : null;
    }

    /** The scene as a Web Scene document. `view`, when given, writes its current camera as the initial view. */
    toJSON(view) {
      const out = copy(this._json) || {};
      out.version = out.version || "1.33";
      out.operationalLayers = this.layers.map(l => l.toJSON());
      if (this.basemap) out.baseMap = this.basemap.toJSON(); else delete out.baseMap;
      out.ground = {
        ...(out.ground || {}),
        layers: this.ground.layers.map(l => l.toJSON()),
        transparency: Math.round((1 - (this.ground.opacity ?? 1)) * 100),
        navigationConstraint: this.ground.navigationConstraint,
      };
      if (this.ground.surfaceColor) out.ground.surfaceColor = this.ground.surfaceColor;
      out.viewingMode = this.initialViewProperties.viewingMode;
      out.spatialReference = this.initialViewProperties.spatialReference || { wkid: 3857 };
      out.initialState = { ...(out.initialState || {}) };
      const viewpoint = view ? view.viewpoint.toJSON() : this.initialViewProperties.viewpoint;
      if (viewpoint) out.initialState.viewpoint = viewpoint;
      if (view) out.initialState.environment = view.environment.toJSON();
      out.presentation = { ...(out.presentation || {}), slides: this.presentation.slides.map(s => s.toJSON()) };
      if (this.clippingArea) out.clippingArea = { clip: this.clippingEnabled, geometry: this.clippingArea.toJSON ? this.clippingArea.toJSON() : this.clippingArea };
      return out;
    }

    static fromJSON(data, portalItem) {
      const scene = new WebScene({ portalItem });
      scene._read(data || {});
      scene._loaded = true;
      return scene;
    }
  }

  watched(WebScene, ["basemap"]);

  /** A basemap: a title and its layers, which are layers of this file. */
  class Basemap {
    constructor({ title = "", baseLayers = [], json = {} } = {}) {
      this.title = title;
      this.baseLayers = new Collection(baseLayers);
      this._json = json;
    }
    static fromJSON(json) {
      return new Basemap({ title: json.title || "", json: copy(json), baseLayers: (json.baseMapLayers || []).map(Layer.fromJSON) });
    }
    clone() { return Basemap.fromJSON(this.toJSON()); }
    toJSON() { return { ...(copy(this._json) || {}), title: this.title, baseMapLayers: this.baseLayers.map(l => l.toJSON()) }; }
  }

  // ----------------------------------------------------------------------------- slides

  /** A slide: where the camera is, which layers show, and the light. `thumbnail.url` is a data address once captured. */
  class Slide {
    constructor(props = {}) {
      this.id = props.id || newId();
      this.title = { text: (props.title && props.title.text) || props.title || "" };
      this.description = { text: (props.description && props.description.text) || "" };
      this.thumbnail = { url: (props.thumbnail && props.thumbnail.url) || "" };
      this.viewpoint = props.viewpoint ? viewpoint(props.viewpoint) : null;
      this.visibleLayers = props.visibleLayers || [];
      this.environment = props.environment || null;
      this.ground = props.ground || null;
      this.baseMap = props.baseMap || null;
      this.hidden = !!props.hidden;
      this.layout = props.layout || undefined;
      this.elements = props.elements || null;
      this._json = props.json || {};
    }
    static fromJSON(json) { return new Slide({ ...json, json: copy(json) }); }
    toJSON() {
      return { ...(copy(this._json) || {}), id: this.id, title: { text: this.title.text }, description: { text: this.description.text },
        thumbnail: { url: this.thumbnail.url }, viewpoint: this.viewpoint ? this.viewpoint.toJSON() : undefined,
        visibleLayers: this.visibleLayers.map(v => ({ id: v.id })), environment: this.environment || undefined,
        ground: this.ground || undefined, baseMap: this.baseMap || undefined,
        hidden: this.hidden || undefined, layout: this.layout || undefined, elements: elementsJson(this.elements) };
    }
    /** Keeps what `view` shows now in this slide: its camera, its layers, its light and a new picture. */
    async updateFrom(view) {
      const made = await Slide.createFrom(view);
      this.viewpoint = made.viewpoint;
      this.thumbnail = made.thumbnail;
      this.visibleLayers = made.visibleLayers;
      this.environment = made.environment;
      return this;
    }
    clone() { return Slide.fromJSON({ ...this.toJSON(), id: newId() }); }
    /** A slide of what `view` shows now, with a picture of it. */
    static async createFrom(view, props = {}) {
      const shot = await view.takeScreenshot({ width: 240, height: 135 });
      return new Slide({
        title: props.title, viewpoint: viewpoint(view.viewpoint.toJSON()), thumbnail: { url: shot.dataUrl },
        visibleLayers: view.map.allLayers.filter(l => l.visible).map(l => ({ id: l.id })),
        environment: view.environment.toJSON(),
      });
    }
    /** Takes `view` to this slide: its camera, its layers, its light. */
    async applyTo(view, options = {}) {
      if (this.visibleLayers && this.visibleLayers.length) {
        const shown = new Set(this.visibleLayers.map(v => v.id));
        for (const layer of view.map.allLayers) if (layer.type !== "group") layer.visible = shown.has(layer.id);
      }
      if (this.environment) view.environment.read(this.environment);
      if (this.viewpoint) await view.goTo(this.viewpoint, options);
    }
  }

  /** A slide's elements as JSON: its analyses through their own `toJSON`, the rest as they are. */
  function elementsJson(e) {
    if (!e) return undefined;
    return { ...copy({ ...e, analyses: undefined }), analyses: (e.analyses || []).map(a => (a && typeof a.toJSON === "function" ? a.toJSON() : copy(a))) };
  }

  // ----------------------------------------------------------------------------- cameras

  /**
   * A Web Scene camera ({ position: { x, y, z, spatialReference }, heading, tilt }) — tilt 0 looks straight down, as
   * ArcGIS measures it; Cesium's pitch is tilt − 90°.
   */
  // A camera's position as Esri JSON ({ x, y, spatialReference }) or as the SDK's short form ({ longitude, latitude }).
  // Null when it does not name a place: a NaN camera stops Cesium's render loop for good, so it is never handed on.
  function cameraToCesium(camera) {
    const p = camera.position || {};
    const sr = reference(p.spatialReference);
    const short = p.x === undefined && p.longitude !== undefined;
    const x = Number(short ? p.longitude : p.x), y = Number(short ? p.latitude : p.y);
    const [lon, lat] = !short && sr.isWebMercator ? lonLat(x, y) : [x, y];
    if (!Number.isFinite(lon) || !Number.isFinite(lat)) return null;
    return {
      destination: C.Cartesian3.fromDegrees(lon, lat, Number(p.z) || 0),
      orientation: { heading: C.Math.toRadians(Number(camera.heading) || 0), pitch: C.Math.toRadians((Number(camera.tilt) || 0) - 90), roll: 0 },
    };
  }
  function cameraFromCesium(camera) {
    const c = C.Cartographic.fromCartesian(camera.positionWC);
    return cameraObject({
      position: { x: C.Math.toDegrees(c.longitude), y: C.Math.toDegrees(c.latitude), z: c.height, spatialReference: { wkid: 4326 } },
      heading: (C.Math.toDegrees(camera.heading) + 360) % 360,
      tilt: Math.max(0, Math.min(180, C.Math.toDegrees(camera.pitch) + 90)),
    });
  }
  /** A camera with `clone()`, `equals()` and `toJSON()`, as the SDK's Camera. */
  function cameraObject(cam) {
    Object.defineProperties(cam, {
      clone: { value: () => cameraObject(copy({ position: cam.position, heading: cam.heading, tilt: cam.tilt })) },
      toJSON: { value: () => copy({ position: cam.position, heading: cam.heading, tilt: cam.tilt }) },
      equals: { value: o => !!o && !!o.position && Math.abs(o.position.x - cam.position.x) < 1e-7 && Math.abs(o.position.y - cam.position.y) < 1e-7
        && Math.abs((o.position.z || 0) - (cam.position.z || 0)) < 0.01 && Math.abs((o.heading || 0) - (cam.heading || 0)) < 1e-4 && Math.abs((o.tilt || 0) - (cam.tilt || 0)) < 1e-4 },
    });
    return cam;
  }
  /** A viewpoint with `clone()` and `toJSON()`, as Scene Viewer's code holds one. */
  function viewpoint(v) {
    const vp = { camera: v && v.camera ? copy(v.camera) : null, targetGeometry: v && v.targetGeometry ? copy(v.targetGeometry) : null };
    Object.defineProperties(vp, {
      clone: { value: () => viewpoint(vp.toJSON()) },
      toJSON: { value: () => ({ ...(vp.camera ? { camera: copy(vp.camera) } : {}), ...(vp.targetGeometry ? { targetGeometry: copy(vp.targetGeometry) } : {}) }) },
    });
    return vp;
  }

  // ----------------------------------------------------------------------------- symbols for 3D

  const rgba = (c, fallback = [128, 128, 128, 255]) => (Array.isArray(c) && c.length >= 3 ? [c[0], c[1], c[2], c.length > 3 ? c[3] : 255] : fallback);
  const colour = c => { const [r, g, b, a] = rgba(c); return new C.Color(r / 255, g / 255, b / 255, a / 255); };

  /** The symbol a renderer gives a feature with these attributes (simple, unique value, class breaks), or null. */
  function symbolFor(renderer, attributes) {
    if (!renderer) return null;
    if (renderer.type === "simple") return renderer.symbol || null;
    if (renderer.type === "uniqueValue") {
      const fields = [renderer.field1, renderer.field2, renderer.field3].filter(Boolean);
      const value = fields.map(f => attributes[f] ?? "<Null>").join(renderer.fieldDelimiter || ",");
      const hit = (renderer.uniqueValueInfos || []).find(i => String(i.value) === String(value))
        || (value === "<Null>" ? (renderer.uniqueValueInfos || []).find(i => i.value === "") : null);
      return hit ? hit.symbol : renderer.defaultSymbol || null;
    }
    if (renderer.type === "classBreaks") {
      const value = Number(attributes[renderer.field]);
      if (!Number.isFinite(value) || value < Number(renderer.minValue ?? -Infinity)) return renderer.defaultSymbol || null;
      const hit = (renderer.classBreakInfos || []).find(i => value <= Number(i.classMaxValue));
      return hit ? hit.symbol : renderer.defaultSymbol || null;
    }
    return renderer.symbol || renderer.defaultSymbol || null;
  }

  /**
   * What a symbol paints, read from either family of ArcGIS symbol: 2D (esriSMS, esriSLS, esriSFS, esriPMS) and 3D
   * (PointSymbol3D, LineSymbol3D, PolygonSymbol3D with their symbol layers). Size is in pixels for points and lines,
   * metres for an extrusion or an object.
   */
  // The most pixels a line is drawn wide, and a point or an icon across. A symbol is data, and a saved scene on dev had
  // a 3D line of size 20000: drawn as asked, a thousand lines each ~26,000 px wide on the ground took the GPU seconds a
  // frame, and every drag waited on it until the tab froze. Sizes in metres (Path, Extrude, Object) are not capped.
  const MAX_LINE_PX = 64, MAX_POINT_PX = 256;
  const px = (v, max) => Math.min(max, v);
  function paintOf(symbol) {
    if (!symbol) return { fill: [0, 121, 193, 200], outline: [255, 255, 255, 255], size: 8, width: 2 };
    if (/^esri(SMS|SFS|SLS|PMS)$/.test(symbol.type)) {
      const o = symbol.outline || {};
      return { fill: rgba(symbol.color, [0, 121, 193, 200]), outline: o.color === null ? null : rgba(o.color, [255, 255, 255, 255]),
        size: px((Number(symbol.size) || 8) * 1.333, MAX_POINT_PX), width: px((Number(symbol.width || o.width) || 1) * 1.333, MAX_LINE_PX),
        picture: symbol.url || symbol.imageData && `data:${symbol.contentType};base64,${symbol.imageData}` };
    }
    const layers = symbol.symbolLayers || [];
    const first = layers[0] || {};
    const material = first.material || {};
    const out = { fill: rgba(material.color, [0, 121, 193, 230]), outline: null, size: px(Number(first.size) || 8, MAX_POINT_PX), width: px(Number(first.size) || 2, MAX_LINE_PX) };
    if (first.outline && first.outline.color) out.outline = rgba(first.outline.color);
    if (first.type === "Extrude") out.extrude = Number(first.size) || 10;
    if (first.type === "Object") { out.object = first.resource && first.resource.primitive || "sphere"; out.height = Number(first.height) || Number(first.size) || 10; out.size = Number(first.width) || out.height; }
    if (first.type === "Icon") out.size = px((Number(first.size) || 8) * 1.333, MAX_POINT_PX);
    // A tube has a real width, and a height and a profile of its own; `size` is the older form of both.
    if (first.type === "Path") {
      out.tube = { width: Number(first.width) || Number(first.size) || 1, height: Number(first.height) || Number(first.width) || Number(first.size) || 1,
        profile: first.profile === "quad" ? "quad" : "circle" };
      out.width = 2;
    }
    if (first.type === "Object" && first.resource && first.resource.href) {
      // A glTF model: drawn itself, at the height asked for or its own, tinted only when its material names a colour.
      out.model = first.resource.href;
      out.height = Number(first.height) || 0;
      out.tint = !!(material.color);
      out.anchor = first.anchor || "origin";
    }
    if (Number.isFinite(Number(first.heading))) out.heading = Number(first.heading);
    out.glow = emissionOf(material);
    // How a marker is seen behind what stands before it; absent, as this viewer has always drawn it.
    if (first.type === "Icon" || first.type === "Text") out.behind = behindOf(first);
    return out;
  }

  /** How strongly a material gives light of its own (`material.emissive`), 0 when it gives none. */
  function emissionOf(material) {
    const s = Number(material && material.emissive && material.emissive.strength);
    return Number.isFinite(s) && s > 0 ? s : 0;
  }

  /** A symbol layer's `occludedVisibility` as one of its three words, or null when it says none. */
  function behindOf(symbolLayer) {
    const mode = symbolLayer && symbolLayer.occludedVisibility && symbolLayer.occludedVisibility.mode;
    return mode === "hidden" || mode === "adaptive" || mode === "visible" ? mode : null;
  }

  /** Every symbol a renderer can draw with. */
  function symbolsOf(renderer) {
    const r = renderer || {};
    return [r.symbol, r.defaultSymbol, ...(r.uniqueValueInfos || []).map(i => i.symbol), ...(r.classBreakInfos || []).map(i => i.symbol),
      ...(r.uniqueValueGroups || []).flatMap(g => (g.classes || []).map(c => c.symbol))].filter(Boolean);
  }
  const glows = renderer => symbolsOf(renderer).some(s => (s.symbolLayers || []).some(l => emissionOf(l.material) > 0));

  /** The visual variables of a renderer that change a feature's size or colour, applied to its paint. */
  function applyVariables(renderer, attributes, paint) {
    for (const v of (renderer && renderer.visualVariables) || []) {
      // `$feature.floors * 3`, the one expression form Scene Viewer writes: a field times metres per unit.
      const expr = /^\$feature\.(\w+)(?:\s*\*\s*([\d.]+))?$/.exec(v.valueExpression || "");
      const value = expr ? Number(attributes[expr[1]]) * (expr[2] ? Number(expr[2]) : 1) : Number(attributes[v.field]);
      if (!Number.isFinite(value)) continue;
      if (v.type === "sizeInfo") {
        if (Array.isArray(v.stops) && v.stops.length) {
          const s = v.stops; let size = s[0].size;
          for (let i = 0; i < s.length; i++) { if (value >= s[i].value) size = s[i].size; }
          if (paint.extrude !== undefined) paint.extrude = size; else paint.size = px(size, MAX_POINT_PX);
        } else if (v.minDataValue !== undefined) {
          const t = Math.max(0, Math.min(1, (value - v.minDataValue) / ((v.maxDataValue - v.minDataValue) || 1)));
          const size = Number(v.minSize) + t * (Number(v.maxSize) - Number(v.minSize));
          if (paint.extrude !== undefined) paint.extrude = size; else paint.size = px(size, MAX_POINT_PX);
        } else if (v.valueUnit && v.valueUnit !== "unknown") {
          // A size in real units read straight from the field: an extrusion's height in metres (Scene Viewer's "height").
          if (paint.extrude !== undefined) paint.extrude = value; else paint.height = value;
        }
      }
      if (v.type === "rotationInfo" && (v.axis || "heading") === "heading") paint.heading = v.rotationType === "arithmetic" ? 90 - value : value;
      if (v.type === "colorInfo" && Array.isArray(v.stops) && v.stops.length) {
        const s = v.stops;
        let lo = s[0]; let hi = s[s.length - 1];
        for (let i = 0; i < s.length - 1; i++) if (value >= s[i].value && value <= s[i + 1].value) { lo = s[i]; hi = s[i + 1]; }
        const t = hi.value === lo.value ? 0 : Math.max(0, Math.min(1, (value - lo.value) / (hi.value - lo.value)));
        paint.tint = true;
        paint.fill = [0, 1, 2, 3].map(k => Math.round(rgba(lo.color)[k] + t * (rgba(hi.color)[k] - rgba(lo.color)[k])));
      }
    }
    return paint;
  }

  // ----------------------------------------------------------------------------- vector tiles as imagery

  /**
   * A VectorTileServer drawn as imagery: each tile read with OpenLayers' MVT reader and painted by the service's own style
   * (vector-tiles.js) onto a canvas. Cesium has no vector tile layer, and this server's grounds are vector tiles (ADR-086).
   * OpenLayers and the style reader are loaded from this origin the first time one is drawn.
   */
  async function vectorTileImagery(service, styleUrl) {
    await loadScripts(["ol.js", "esri-symbols.js", "vector-tiles.js"], () => root.ol && root.GraticulaVectorTiles && root.GraticulaEsriSymbols);
    const ol = root.ol;
    const style = await readJson(styleUrl || `${service}/resources/styles/root.json`).catch(() => null);
    const styleFn = style && Array.isArray(style.layers) ? root.GraticulaVectorTiles.glStyle(ol, style) : root.GraticulaEsriSymbols.plainStyle(ol, "#b9c4bd");
    // Full features, not render features: each geometry is moved into the tile's pixels before it is drawn.
    const format = new ol.format.MVT({ featureClass: ol.Feature });
    const tilingScheme = new C.WebMercatorTilingScheme();
    const size = 256;
    const errorEvent = new C.Event();
    const world = 20037508.342789244;
    return {
      tileWidth: size, tileHeight: size, minimumLevel: 0, maximumLevel: 22, tilingScheme, rectangle: tilingScheme.rectangle,
      tileDiscardPolicy: undefined, errorEvent, credit: undefined, proxy: undefined, hasAlphaChannel: true, ready: true, readyPromise: Promise.resolve(true),
      getTileCredits: () => [],
      pickFeatures: () => undefined,
      requestImage: async (x, y, level) => {
        const span = (2 * world) / Math.pow(2, level);
        const box = [-world + x * span, world - (y + 1) * span, -world + (x + 1) * span, world - y * span];
        const canvas = document.createElement("canvas");
        canvas.width = size; canvas.height = size;
        const response = await fetchFor(`${service}/tile/${level}/${y}/${x}.pbf`);
        if (!response.ok) return canvas;
        const data = await response.arrayBuffer();
        const features = format.readFeatures(data, { extent: box, featureProjection: "EPSG:3857" });
        const ctx = canvas.getContext("2d");
        const vector = ol.render.toContext(ctx, { size: [size, size], pixelRatio: 1 });
        const resolution = span / size;
        const toPixel = (input, output, dim) => {
          for (let i = 0; i < input.length; i += dim) {
            output[i] = (input[i] - box[0]) / span * size;
            output[i + 1] = (box[3] - input[i + 1]) / span * size;
          }
          return output;
        };
        for (const feature of features) {
          let styles = typeof styleFn === "function" ? styleFn(feature, resolution) : styleFn;
          if (!styles) continue;
          if (!Array.isArray(styles)) styles = [styles];
          const geometry = feature.getGeometry();
          if (!geometry) continue;
          const flat = geometry.clone ? geometry.clone() : null;
          if (!flat) continue;
          flat.applyTransform(toPixel);
          const drawn = new ol.Feature(flat);
          for (const k of Object.keys(feature.getProperties())) if (k !== "geometry") drawn.set(k, feature.get(k));
          for (const s of styles) { try { vector.drawFeature(drawn, s); } catch { /* a style this context cannot draw */ } }
        }
        return canvas;
      },
    };
  }

  const scriptsLoading = new Map();
  function loadScripts(list, ready) {
    if (ready()) return Promise.resolve();
    const key = list.join("|");
    if (!scriptsLoading.has(key)) {
      scriptsLoading.set(key, list.reduce((p, src) => p.then(() => new Promise((resolve, reject) => {
        if (src === "ol.js" && root.ol) { resolve(); return; }
        const tag = document.createElement("script");
        tag.src = src;
        tag.onload = () => resolve();
        tag.onerror = () => reject(new Error(`${src} could not be loaded from this server`));
        document.head.append(tag);
      })), Promise.resolve()));
    }
    return scriptsLoading.get(key);
  }

  // ----------------------------------------------------------------------------- environment

  /** The light and the weather, as the Web Scene keeps them (`initialState.environment`). */
  class Environment extends Watchable {
    constructor(view) {
      super();
      this.view = view;
      this.lighting = { date: new Date(), directShadowsEnabled: false, displayUTCOffset: null, cameraTrackingEnabled: false, glow: null };
      this.weather = { type: "sunny", cloudCover: 0.5, precipitation: 0.5, fogStrength: 0.5 };
      this.atmosphereEnabled = true;
      this.starsEnabled = true;
    }
    read(json) {
      if (!json) return;
      const l = json.lighting || {};
      if (l.datetime || l.date) this.lighting.date = new Date(l.datetime || l.date);
      if (l.directShadows !== undefined) this.lighting.directShadowsEnabled = !!l.directShadows;
      if (l.directShadowsEnabled !== undefined) this.lighting.directShadowsEnabled = !!l.directShadowsEnabled;
      if (l.displayUTCOffset !== undefined) this.lighting.displayUTCOffset = l.displayUTCOffset;
      // The light around surfaces that give light of their own: 0 to 1, or none (`lighting.glow`, web scene 1.36).
      if ("glow" in l) this.lighting.glow = l.glow && Number.isFinite(Number(l.glow.intensity)) ? { intensity: Math.max(0, Math.min(1, Number(l.glow.intensity))) } : null;
      if (json.weather) this.weather = { ...this.weather, ...json.weather };
      if (json.atmosphereEnabled !== undefined) this.atmosphereEnabled = !!json.atmosphereEnabled;
      if (json.starsEnabled !== undefined) this.starsEnabled = !!json.starsEnabled;
      this.apply();
    }
    toJSON() {
      return { lighting: { datetime: this.lighting.date.getTime(), directShadows: !!this.lighting.directShadowsEnabled,
        ...(this.lighting.displayUTCOffset !== null ? { displayUTCOffset: this.lighting.displayUTCOffset } : {}),
        ...(this.lighting.glow ? { glow: { intensity: this.lighting.glow.intensity } } : {}) },
      weather: copy(this.weather), atmosphereEnabled: this.atmosphereEnabled, starsEnabled: this.starsEnabled };
    }
    /** Puts the light and the weather on the scene. */
    apply() {
      const w = this.view.engine;
      if (!w) return;
      const scene = w.scene;
      w.clock.shouldAnimate = false;
      w.clock.currentTime = C.JulianDate.fromDate(this.lighting.date);
      scene.globe.enableLighting = true;
      w.shadows = !!this.lighting.directShadowsEnabled;
      if (scene.shadowMap) { scene.shadowMap.softShadows = true; scene.shadowMap.darkness = 0.4; }
      if (scene.skyAtmosphere) scene.skyAtmosphere.show = this.atmosphereEnabled;
      if (scene.skyBox) scene.skyBox.show = this.starsEnabled;
      const t = this.weather.type;
      scene.fog.enabled = true;
      scene.fog.density = t === "foggy" ? 0.0006 * (0.3 + Number(this.weather.fogStrength || 0.5)) : t === "rainy" || t === "snowy" ? 0.00025 : t === "cloudy" ? 0.00015 : 0.0001;
      if (scene.skyAtmosphere) {
        scene.skyAtmosphere.brightnessShift = t === "sunny" ? 0 : t === "cloudy" ? -0.2 : -0.35;
        scene.skyAtmosphere.saturationShift = t === "sunny" ? 0 : -0.4;
      }
      this.view._weatherEffect(t, this.weather);
      this.view._applyGlow();
      scene.requestRender();
      this._notify("change", this);
    }
  }

  // ----------------------------------------------------------------------------- geometries and graphics

  /** A point in its system as degrees [lon, lat], or null where the system is not one this converts. */
  function toDegrees(x, y, sr) {
    const r = reference(sr);
    if (r.isWebMercator) return lonLat(x, y);
    if (r.isGeographic) return [x, y];
    return null;
  }

  const GEOMETRY_TYPE = { esriGeometryPoint: "point", esriGeometryMultipoint: "multipoint", esriGeometryPolyline: "polyline",
    esriGeometryPolygon: "polygon", esriGeometryEnvelope: "extent" };

  /**
   * A geometry — Esri JSON, or the SDK's short form (`{ type: "point", longitude, latitude }`) — as the scene's code reads
   * one: `type`, `spatialReference`, the coordinates as given, `extent`, a point's `longitude` and `latitude`, `toJSON()`.
   * Null for nothing, or for a shape with no coordinates.
   */
  function geometry(g) {
    if (!g || typeof g !== "object") return null;
    if (g._gjsGeometry) return g;
    if (typeof g.toJSON === "function" && g.xmin === undefined && !g.rings && !g.paths && !g.points && g.x === undefined) g = g.toJSON();
    const degrees = g.longitude !== undefined || g.latitude !== undefined;
    const sr = reference(g.spatialReference || (degrees ? { wkid: 4326 } : null));
    let type = GEOMETRY_TYPE[g.type] || g.type;
    if (g.xmin !== undefined) type = "extent";
    else if (g.rings) type = "polygon";
    else if (g.paths) type = "polyline";
    else if (g.points) type = "multipoint";
    else if (g.x !== undefined || degrees) type = "point";
    if (!["point", "multipoint", "polyline", "polygon", "extent"].includes(type)) return null;
    const out = { type, spatialReference: sr };
    if (type === "point") {
      out.x = Number(degrees && g.x === undefined ? g.longitude : g.x);
      out.y = Number(degrees && g.y === undefined ? g.latitude : g.y);
      if (Number.isFinite(Number(g.z))) out.z = Number(g.z);
      if (!Number.isFinite(out.x) || !Number.isFinite(out.y)) return null;
    } else if (type === "extent") {
      for (const k of ["xmin", "ymin", "xmax", "ymax"]) out[k] = Number(g[k]);
    } else {
      const key = type === "polygon" ? "rings" : type === "polyline" ? "paths" : "points";
      out[key] = copy(g[key]) || [];
    }
    const deg = c => toDegrees(Number(c[0]), Number(c[1]), sr);
    Object.defineProperties(out, {
      _gjsGeometry: { value: true },
      /** The coordinates in degrees, as parts of [lon, lat, z]: one part for a point or an extent's ring. */
      parts: { get() {
        const z = c => (c.length > 2 && Number.isFinite(Number(c[2])) ? Number(c[2]) : 0);
        const conv = list => list.map(c => { const d = deg(c); return d ? [d[0], d[1], z(c)] : null; }).filter(Boolean);
        if (type === "point") { const d = deg([out.x, out.y]); return d ? [[[d[0], d[1], out.z || 0]]] : []; }
        if (type === "extent") return [conv([[out.xmin, out.ymin], [out.xmax, out.ymin], [out.xmax, out.ymax], [out.xmin, out.ymax], [out.xmin, out.ymin]])];
        if (type === "multipoint") return out.points.map(c => conv([c]));
        return (out.rings || out.paths).map(conv);
      } },
      longitude: { get() { return type === "point" ? (deg([out.x, out.y]) || [])[0] : undefined; } },
      latitude: { get() { return type === "point" ? (deg([out.x, out.y]) || [])[1] : undefined; } },
      extent: { get() {
        if (type === "extent") return extent(out);
        const all = out.type === "point" ? [[out.x, out.y]] : (out.rings || out.paths || out.points.map(p => [p])).flat();
        if (!all.length) return null;
        const xs = all.map(c => Number(c[0])), ys = all.map(c => Number(c[1]));
        const box = extent({ xmin: Math.min(...xs), ymin: Math.min(...ys), xmax: Math.max(...xs), ymax: Math.max(...ys), spatialReference: sr });
        Object.defineProperty(box, "center", { value: geometry({ x: (box.xmin + box.xmax) / 2, y: (box.ymin + box.ymax) / 2, spatialReference: sr }) });
        return box;
      } },
      centroid: { get() { const e = this.extent; return e && e.center; } },
      clone: { value: () => geometry(out.toJSON()) },
      toJSON: { value: () => {
        const json = { spatialReference: { wkid: sr.wkid } };
        if (type === "point") Object.assign(json, { x: out.x, y: out.y }, out.z !== undefined ? { z: out.z } : {});
        else if (type === "extent") Object.assign(json, { xmin: out.xmin, ymin: out.ymin, xmax: out.xmax, ymax: out.ymax });
        else json[type === "polygon" ? "rings" : type === "polyline" ? "paths" : "points"] = copy(out.rings || out.paths || out.points);
        return json;
      } },
    });
    return out;
  }

  /**
   * A geometry in another reference, where one is WGS 84 degrees and the other Web Mercator; any other pair, or none
   * asked for, answers the geometry as it is.
   */
  function inReference(g, to) {
    if (!g || !to) return g;
    const from = g.spatialReference;
    const R = 6378137, D = Math.PI / 180;
    let f = null, wkid = null;
    if (from.isWGS84 && to.isWebMercator) {
      f = c => [R * c[0] * D, R * Math.log(Math.tan(Math.PI / 4 + Math.max(-85.0511, Math.min(85.0511, c[1])) * D / 2)), ...c.slice(2)];
      wkid = to.wkid;
    } else if (from.isWebMercator && to.isWGS84) {
      f = c => [c[0] / R / D, (2 * Math.atan(Math.exp(c[1] / R)) - Math.PI / 2) / D, ...c.slice(2)];
      wkid = 4326;
    }
    if (!f) return g;
    const json = g.toJSON();
    json.spatialReference = { wkid };
    if (g.type === "point") { const [x, y] = f([json.x, json.y]); json.x = x; json.y = y; }
    else if (g.type === "extent") { const [x1, y1] = f([json.xmin, json.ymin]); const [x2, y2] = f([json.xmax, json.ymax]); Object.assign(json, { xmin: x1, ymin: y1, xmax: x2, ymax: y2 }); }
    else if (json.points) json.points = json.points.map(f);
    else { const key = json.rings ? "rings" : "paths"; json[key] = json[key].map(part => part.map(f)); }
    return geometry(json);
  }

  /** A shape on the scene with its look and its values, as the SDK's Graphic: `geometry`, `symbol`, `attributes`. */
  class Graphic extends Watchable {
    constructor(o = {}) {
      super();
      this.attributes = o.attributes || {};
      this.popupTemplate = o.popupTemplate || null;
      this.layer = o.layer || null;
      this.geometry = o.geometry || null;
      this.symbol = o.symbol || null;
      this.visible = o.visible !== false;
    }
    clone() { return new Graphic({ geometry: this.geometry && this.geometry.toJSON(), symbol: copy(this.symbol), attributes: { ...this.attributes }, popupTemplate: this.popupTemplate }); }
    toJSON() { return { geometry: this.geometry ? this.geometry.toJSON() : null, symbol: this.symbol ? symbolJson(this.symbol) : null, attributes: { ...this.attributes } }; }
  }
  Graphic.normalise = { geometry: g => geometry(g) };
  watched(Graphic, ["geometry", "symbol", "visible"]);

  /**
   * Shapes drawn on the scene and kept nowhere, as the SDK's GraphicsLayer: `graphics`, `add`, `addMany`, `remove`,
   * `removeAll`. Drawn on the ground unless its `elevationInfo` says otherwise.
   */
  class GraphicsLayer extends Layer {
    constructor(props = {}) {
      super({ ...props, type: "graphics" });
      this.listMode = props.listMode || "show";
      this.elevationInfo = props.elevationInfo || { mode: "on-the-ground" };
      this.graphics = new Collection();
      this._watching = new Map();
      this.graphics.on("change", ({ added, removed }) => {
        for (const g of removed) { this._watching.get(g)?.remove(); this._watching.delete(g); }
        for (const g of added) {
          if (!g.layer) g.layer = this;
          this._watching.set(g, g.watch(["geometry", "symbol", "visible"], () => this._changed()));
        }
        this._changed();
      });
      if (props.graphics) this.addMany(props.graphics);
      this.loaded = true;
      this.loadStatus = "loaded";
    }
    _changed() {
      if (this._pending) return;
      this._pending = true;
      queueMicrotask(() => { this._pending = false; this.emit("graphics", this); });
    }
    add(g) { this.graphics.add(g instanceof Graphic ? g : new Graphic(g)); }
    addMany(list) { this.graphics.addMany([...list].map(g => (g instanceof Graphic ? g : new Graphic(g)))); }
    remove(g) { this.graphics.remove(g); }
    removeMany(list) { for (const g of [...list]) this.graphics.remove(g); }
    removeAll() { this.graphics.removeAll(); }
    get fullExtent() {
      const boxes = this.graphics.toArray().map(g => g.geometry && degreesOf(g.geometry.extent)).filter(Boolean);
      if (!boxes.length) return null;
      return extent({ xmin: Math.min(...boxes.map(b => b[0])), ymin: Math.min(...boxes.map(b => b[1])), xmax: Math.max(...boxes.map(b => b[2])), ymax: Math.max(...boxes.map(b => b[3])), spatialReference: { wkid: 4326 } });
    }
    set fullExtent(_) { /* computed from the graphics */ }
  }

  /** The look a graphic is drawn with when it has none of its own. */
  const DEFAULT_SYMBOL = {
    point: { type: "esriSMS", style: "esriSMSCircle", size: 9, color: [255, 176, 0, 255], outline: { color: [255, 255, 255, 255], width: 1.5 } },
    polyline: { type: "esriSLS", color: [255, 176, 0, 255], width: 2.5 },
    polygon: { type: "esriSFS", color: [255, 176, 0, 64], outline: { color: [255, 176, 0, 255], width: 2 } },
  };

  /** Entities drawing one graphic in a data source; the shapes follow the layer's elevation mode. */
  function graphicEntities(source, graphic, layer) {
    const g = graphic.geometry;
    if (!g || graphic.visible === false) return;
    const kind = g.type === "multipoint" ? "point" : g.type === "extent" ? "polygon" : g.type;
    const paint = paintOf(symbolJson(graphic.symbol || DEFAULT_SYMBOL[kind]));
    const mode = (layer && layer.elevationInfo && layer.elevationInfo.mode) || "on-the-ground";
    const onGround = mode === "on-the-ground";
    const offset = Number(layer && layer.elevationInfo && layer.elevationInfo.offset) || 0;
    const at = c => C.Cartesian3.fromDegrees(c[0], c[1], (onGround ? 0 : c[2] || 0) + offset);
    const fill = colour(paint.fill);
    const edge = paint.outline ? colour(paint.outline) : null;
    const add = props => { const e = source.entities.add({ ...props, properties: graphic.attributes || {} }); e._gjsGraphic = graphic; e._gjsLayer = layer; return e; };
    const parts = g.parts;
    if (kind === "point") {
      for (const part of parts) for (const c of part) {
        if (paint.picture) add({ position: at(c), billboard: { image: paint.picture, width: paint.size, height: paint.size, heightReference: onGround ? C.HeightReference.CLAMP_TO_GROUND : C.HeightReference.NONE, disableDepthTestDistance: Number.POSITIVE_INFINITY } });
        else add({ position: at(c), point: { pixelSize: Math.max(3, paint.size), color: fill, outlineColor: edge || C.Color.WHITE, outlineWidth: edge ? Math.max(1, paint.width) : 0,
          heightReference: onGround ? C.HeightReference.CLAMP_TO_GROUND : C.HeightReference.NONE, disableDepthTestDistance: Number.POSITIVE_INFINITY } });
      }
    } else if (kind === "polyline") {
      for (const part of parts) if (part.length > 1) add({ polyline: { positions: part.map(at), width: Math.max(1, paint.width), material: fill, clampToGround: onGround } });
    } else if (parts.length && parts[0].length > 2) {
      add({ polygon: { hierarchy: new C.PolygonHierarchy(parts[0].map(at), parts.slice(1).map(r => new C.PolygonHierarchy(r.map(at)))), material: fill,
        perPositionHeight: !onGround, classificationType: onGround ? C.ClassificationType.BOTH : undefined } });
      if (edge) for (const ring of parts) add({ polyline: { positions: ring.map(at), width: Math.max(1, paint.width), material: edge, clampToGround: onGround } });
    }
  }

  // ----------------------------------------------------------------------------- light of its own, models and tubes

  /** A colour as the renderer adds light in, with its brightest part above white by the strength asked for: not far, since the tone
   *  map turns what is much brighter than white towards white, and an orange lamp should stay orange. */
  const GLOW_GLSL = `vec3 gjsLight(vec3 srgb, float strength) {
      vec3 c = pow(max(srgb, vec3(0.02)), vec3(2.2));
      return c * (1.0 + 0.8 * strength) / max(c.r, max(c.g, c.b));
    }`;
  let glowReady = false;
  const glowMaterials = new Map();

  /** An entity's material that is its colour and light of the same colour. One for each colour and strength, so shapes alike are drawn together. */
  function glowMaterial(fill, strength) {
    if (!glowReady) {
      glowReady = true;
      C.Material._materialCache.addMaterial("GraticulaGlow", {
        fabric: { type: "GraticulaGlow", uniforms: { color: new C.Color(1, 1, 1, 1), strength: 1 },
          source: `${GLOW_GLSL}
            czm_material czm_getMaterial(czm_materialInput input_) {
              czm_material m = czm_getDefaultMaterial(input_);
              m.diffuse = czm_gammaCorrect(color).rgb * 0.3;
              m.emission = gjsLight(color.rgb, strength);
              m.alpha = color.a;
              return m;
            }` },
        translucent: m => m.uniforms.color.alpha < 1,
      });
    }
    const key = `${fill.join(",")}/${strength}`;
    if (!glowMaterials.has(key)) glowMaterials.set(key, new GlowMaterial(colour(fill), strength));
    return glowMaterials.get(key);
  }
  class GlowMaterial {
    constructor(color, strength) { this.color = color; this.strength = strength; this._gjsGlow = true; this._faded = new Map(); this.definitionChanged = new C.Event(); }
    get isConstant() { return true; }
    getType() { return "GraticulaGlow"; }
    getValue(_time, result = {}) { result.color = C.Color.clone(this.color, result.color); result.strength = this.strength; return result; }
    equals(other) { return this === other || (other instanceof GlowMaterial && C.Color.equals(this.color, other.color) && this.strength === other.strength); }
    withOpacity(o) {
      if (o >= 1) return this;
      const key = o.toFixed(2);
      if (!this._faded.has(key)) this._faded.set(key, new GlowMaterial(this.color.withAlpha(this.color.alpha * o), this.strength));
      return this._faded.get(key);
    }
  }

  const modelGlows = new Map();
  /** A glTF model's own colours, giving light. */
  function modelGlow(strength) {
    if (!modelGlows.has(strength)) modelGlows.set(strength, new C.CustomShader({ fragmentShaderText: `
      void fragmentMain(FragmentInput fsInput, inout czm_modelMaterial material) {
        material.emissive = material.diffuse * (1.0 + 0.8 * ${strength.toFixed(3)}) / max(0.05, max(material.diffuse.r, max(material.diffuse.g, material.diffuse.b)));
      }` }));
    return modelGlows.get(strength);
  }

  /**
   * A tileset's light, as the shader that adds it, or null when its renderer gives none. The layer's colours are put on
   * after a shader of ours has run, so the light is written white, as bright as the feature's own colour needs; where
   * the classes differ in strength, a feature's class is known by its colour.
   */
  function tileGlow(renderer) {
    if (!glows(renderer)) return null;
    const classes = new Map();
    for (const s of symbolsOf(renderer)) { const p = paintOf(s); classes.set(p.fill.slice(0, 3).join(","), p.glow || 0); }
    const strengths = [...new Set(classes.values())];
    const pick = strengths.length === 1 ? `float s = ${strengths[0].toFixed(3)};`
      : `float s = 0.0; float near = 0.02;
         ${[...classes].map(([c, s]) => { const v = c.split(",").map(n => (Number(n) / 255).toFixed(4)).join(", ");
    return `{ float d = distance(f.color.rgb, vec3(${v})); if (d < near) { near = d; s = ${s.toFixed(3)}; } }`; }).join("\n         ")}`;
    return `
      void fragmentMain(FragmentInput fsInput, inout czm_modelMaterial material) {
        #ifdef HAS_SELECTED_FEATURE_ID
        SelectedFeature f;
        selectedFeatureIdStage(f, fsInput.featureIds);
        ${pick}
        vec3 c = pow(max(f.color.rgb, vec3(0.02)), vec3(2.2));
        if (s > 0.0) material.emissive = vec3((1.0 + 0.8 * s) / max(c.r, max(c.g, c.b)));
        #else
        material.emissive = material.diffuse * (1.0 + 0.8 * ${Math.max(...strengths).toFixed(3)}) / max(0.05, max(material.diffuse.r, max(material.diffuse.g, material.diffuse.b)));
        #endif
      }`;
  }

  /**
   * Cesium's bloom, taking only what is brighter than white: its own takes any bright pixel, and a white building or a
   * cloud would shine beside a lamp. The amount is written in the shader's own `contrast`.
   */
  function haloOf(scene) {
    const bloom = scene.postProcessStages && scene.postProcessStages.bloom;
    if (!bloom || bloom._gjsHalo === false) return null;
    if (!bloom._gjsHalo) {
      const bright = bloom.get(0) && bloom.get(0).get && bloom.get(0).get(0);
      const whole = bloom.get(1);
      if (!bright || !whole || typeof bright._fragmentShader !== "string") { bloom._gjsHalo = false; return null; }
      bright._fragmentShader = `uniform sampler2D colorTexture;
        uniform float contrast;
        uniform float brightness;
        in vec2 v_textureCoordinates;
        void main(void) {
          vec3 c = texture(colorTexture, v_textureCoordinates).rgb;
          float top = max(c.r, max(c.g, c.b));
          float over = clamp(top - 1.0 + brightness * 0.0, 0.0, 0.8) / 0.8;
          out_FragColor = vec4(c / max(top, 0.0001) * over * contrast, 1.0);
        }`;
      // Kept above white and unbanded until the tone is mapped.
      whole._pixelDatatype = C.PixelDatatype.HALF_FLOAT;
      bloom.uniforms.delta = 1; bloom.uniforms.sigma = 3.2; bloom.uniforms.stepSize = 2;
      bloom._gjsHalo = true;
    }
    return bloom;
  }

  /**
   * Whether a picture or a label standing on the ground is in front of it, Cesium asks at its anchor — and then lets the
   * ground cut the part below the anchor all the same when the ground is the bare ellipsoid. Its shader is mended as it
   * is built, so the answer at the anchor is the answer for the whole marker; what stands before it still hides it.
   */
  function wholeOnGround() {
    const P = C.ShaderProgram;
    if (!P || !P.replaceCache || P._gjsWhole) return;
    P._gjsWhole = true;
    const was = P.replaceCache, asked = "getRelativeEyeDepth(eyeDepth, distanceToEllipsoid, czm_epsilon3) > 0.0";
    P.replaceCache = options => {
      const s = options.fragmentShaderSource;
      if (s && Array.isArray(s.sources) && (s.defines || []).includes("VS_THREE_POINT_DEPTH_CHECK")) s.sources = s.sources.map(x => (typeof x === "string" ? x.replace(asked, "true") : x));
      return was.call(P, options);
    };
  }

  const discs = new Map();
  /**
   * A round marker as a picture. A picture on the ground is tested against the ground at its anchor, so the ground does
   * not cut its lower half as it does a point's; a marker that things may hide is therefore drawn as one.
   */
  function disc(size, fill, edge) {
    const key = [size, fill.toCssColorString(), edge && edge.toCssColorString()].join();
    if (!discs.has(key)) {
      const k = 2, c = document.createElement("canvas"), whole = size + (edge ? 2 : 0);
      c.width = c.height = Math.ceil(whole + 2) * k;
      const g = c.getContext("2d"), mid = c.width / 2;
      g.beginPath(); g.arc(mid, mid, size / 2 * k, 0, Math.PI * 2);
      g.fillStyle = fill.toCssColorString(); g.fill();
      if (edge) { g.lineWidth = k; g.strokeStyle = edge.toCssColorString(); g.stroke(); }
      discs.set(key, { image: c.toDataURL(), width: c.width / k, height: c.height / k });
    }
    return discs.get(key);
  }

  /** A marker or a label drawn faint, for the part of it that is behind something. */
  function faded(kind, graphics) {
    const thin = c => (c ? c.withAlpha(c.alpha * 0.35) : undefined);
    if (kind === "point") return { ...graphics, color: thin(graphics.color), outlineColor: thin(graphics.outlineColor) };
    if (kind === "label") return { ...graphics, fillColor: thin(graphics.fillColor), outlineColor: thin(graphics.outlineColor) };
    return { ...graphics, color: C.Color.WHITE.withAlpha(0.35) };
  }

  const modelSizes = new Map();
  /**
   * A glTF model's height and the height of its foot, in its own metres (`{ height, bottom }`), read from the bounds the
   * file states for its points. Null when it cannot be read; the model is then drawn at its own size.
   */
  function modelSize(href) {
    if (!modelSizes.has(href)) modelSizes.set(href, (async () => {
      try {
        const bytes = await (await fetchFor(href)).arrayBuffer();
        const head = new DataView(bytes);
        const text = head.getUint32(0, true) === 0x46546C67 ? new Uint8Array(bytes, 20, head.getUint32(12, true)) : new Uint8Array(bytes);
        return gltfHeight(JSON.parse(new TextDecoder().decode(text)));
      } catch (e) { console.warn("A model's size was not read", e); return null; }
    })());
    return modelSizes.get(href);
  }

  /** The lowest and highest point of a glTF document's scene, its nodes' own places counted. */
  function gltfHeight(doc) {
    let low = Infinity, high = -Infinity;
    const local = n => (n.matrix ? C.Matrix4.fromArray(n.matrix) : C.Matrix4.fromTranslationQuaternionRotationScale(
      C.Cartesian3.fromArray(n.translation || [0, 0, 0]), C.Quaternion.unpack(n.rotation || [0, 0, 0, 1]), C.Cartesian3.fromArray(n.scale || [1, 1, 1])));
    const walk = (i, parent) => {
      const n = doc.nodes[i];
      const m = C.Matrix4.multiply(parent, local(n), new C.Matrix4());
      for (const p of (n.mesh !== undefined && doc.meshes[n.mesh].primitives) || []) {
        const a = doc.accessors[p.attributes.POSITION];
        if (!a || !a.min || !a.max) continue;
        for (let k = 0; k < 8; k++) {
          const at = C.Matrix4.multiplyByPoint(m, new C.Cartesian3(k & 1 ? a.max[0] : a.min[0], k & 2 ? a.max[1] : a.min[1], k & 4 ? a.max[2] : a.min[2]), new C.Cartesian3());
          low = Math.min(low, at.y); high = Math.max(high, at.y);
        }
      }
      for (const c of n.children || []) walk(c, m);
    };
    for (const i of ((doc.scenes || [])[doc.scene || 0] || { nodes: [] }).nodes || []) walk(i, C.Matrix4.IDENTITY);
    return high > low ? { height: high - low, bottom: low } : null;
  }

  /** A tube's cross-section in metres. */
  function tubeShape(tube) {
    const w = tube.width / 2, h = tube.height / 2;
    if (tube.profile === "quad") return [[-w, -h], [w, -h], [w, h], [-w, h]].map(p => new C.Cartesian2(p[0], p[1]));
    return Array.from({ length: 16 }, (_, i) => new C.Cartesian2(w * Math.cos(i * Math.PI / 8), h * Math.sin(i * Math.PI / 8)));
  }

  /** A tube's path, points that fall on each other left out: the engine cannot turn a corner of no length. */
  function tubePath(line, height) {
    const kept = line.filter((c, i) => i === 0 || Math.abs(c[0] - line[i - 1][0]) + Math.abs(c[1] - line[i - 1][1]) > 1e-7);
    return kept.map(c => C.Cartesian3.fromDegrees(c[0], c[1], height(c)));
  }

  /** The colour a highlighted feature is drawn in, as the SDK's default highlight. */
  const HIGHLIGHT = "#00ffff";

  // ----------------------------------------------------------------------------- the view

  const QUALITY = { low: { globe: 4, tiles: 32, scale: 0.75 }, medium: { globe: 2, tiles: 16, scale: 1 }, high: { globe: 1.33, tiles: 8, scale: 1 } };

  /**
   * Draws a WebScene in a container with CesiumJS.
   *
   * @param {object} o
   * @param {HTMLElement|string} o.container @param {WebScene} o.map
   * @param {"global"|"local"} [o.viewingMode] A local scene is flat (Cesium's Columbus view), in Web Mercator.
   * @param {"low"|"medium"|"high"} [o.qualityProfile]
   */
  class SceneView extends Watchable {
    constructor(o) {
      super();
      this.container = typeof o.container === "string" ? document.getElementById(o.container) : o.container;
      this.map = o.map;
      this.viewingMode = o.viewingMode || (o.map && o.map.initialViewProperties.viewingMode) || "global";
      this._quality = o.qualityProfile || "medium";
      this.spatialReference = reference({ wkid: this.viewingMode === "local" ? 3857 : 4326 });
      const nav = { wheel: true, touch: true };
      const self = this;
      this.navigation = {
        get mouseWheelZoomEnabled() { return nav.wheel; },
        set mouseWheelZoomEnabled(v) { nav.wheel = !!v; self._applyNavigation(nav); },
        get browserTouchPanEnabled() { return nav.touch; },
        set browserTouchPanEnabled(v) { nav.touch = !!v; self._applyNavigation(nav); },
      };
      this._clip = o.clippingArea || null;
      this.analyses = new Collection();
      // An analysis put in the view draws itself there, and takes itself away when it leaves (graticula-scene-tools.js).
      this.analyses.on("change", ({ added, removed }) => {
        for (const a of removed) if (a && typeof a.detach === "function") a.detach(this);
        for (const a of added) if (a && typeof a.attach === "function") this.when(() => a.attach(this)).catch(() => {});
      });
      this.environment = new Environment(this);
      // The view's corner controls: an element, or a widget with a `container`, added at a corner; one added under a name
      // (`add(el, { position, name })`, as the zoom buttons are) is taken away by that name, as the SDK's are.
      const named = new Map();
      const elementOf = x => (x && x.nodeType ? x : x && x.container && x.container.nodeType ? x.container : null);
      this.ui = {
        add: (x, where) => {
          const el = elementOf(x);
          const position = typeof where === "string" ? where : where && where.position;
          if (where && where.name) named.set(where.name, el);
          this._uiAdd(el, position);
        },
        remove: x => { const el = typeof x === "string" ? named.get(x) : elementOf(x); if (typeof x === "string") named.delete(x); if (el) el.remove(); },
        get components() { return [...named.keys()]; },
        set components(list) { for (const [name, el] of [...named]) if (!(list || []).includes(name)) { el.remove(); named.delete(name); } },
      };
      this.graphics = new GraphicsLayer({ listMode: "hide", title: "" });
      this._clicks = new Set();
      this._startCamera = o.camera || null;
      this.stationary = true;
      this._views = new Map();
      this._ready = this._build(o).catch(e => { this._failed = e; throw e; });
    }

    when(ok, fail) { return ok || fail ? this._ready.then(ok, fail) : this._ready; }

    /** The mouse wheel's zoom and one finger's pan, which a page that scrolls may want off. */
    _applyNavigation(nav) {
      const c = this.engine && this.engine.scene.screenSpaceCameraController;
      if (!c) return;
      c.zoomEventTypes = nav.wheel ? [C.CameraEventType.WHEEL, C.CameraEventType.PINCH, C.CameraEventType.RIGHT_DRAG]
        : [C.CameraEventType.PINCH, C.CameraEventType.RIGHT_DRAG];
      // One finger off: the browser keeps a vertical swipe for the page, which then scrolls past the scene.
      this.container.style.touchAction = nav.touch ? "none" : "pan-y";
    }

    /** A local scene's clip: the ground and the layers outside an extent are not drawn. */
    get clippingArea() { return this._clip; }
    set clippingArea(area) {
      this._clip = area || null;
      const w = this.engine;
      if (!w) return;
      const box = area ? degreesOf(area) : null;
      w.scene.globe.cartographicLimitRectangle = box ? C.Rectangle.fromDegrees(box[0], box[1], box[2], box[3]) : C.Rectangle.MAX_VALUE;
      w.scene.globe.showSkirts = !box;
      w.scene.requestRender();
    }

    get qualityProfile() { return this._quality; }
    set qualityProfile(q) { this._quality = QUALITY[q] ? q : "medium"; this._applyQuality(); }

    async _build(o) {
      await load();
      // WebGL at all: a browser without it cannot draw a scene, and says so through when()'s rejection.
      const probe = document.createElement("canvas");
      if (!(probe.getContext("webgl2") || probe.getContext("webgl"))) throw new Error("WebGL is not available");
      const local = this.viewingMode === "local";
      const widget = new C.CesiumWidget(this.container, {
        baseLayer: false,
        terrainProvider: new C.EllipsoidTerrainProvider(),
        sceneMode: local ? C.SceneMode.COLUMBUS_VIEW : C.SceneMode.SCENE3D,
        mapProjection: local ? new C.WebMercatorProjection() : undefined,
        requestRenderMode: true,
        maximumRenderTimeChange: Infinity,
        shadows: false,
        msaaSamples: 4,
        contextOptions: { webgl: { preserveDrawingBuffer: true } },
      });
      this.engine = widget;
      // Cesium's link to the full list of credits, named in words the page translates (ux round 93).
      const more = widget.creditContainer && widget.creditContainer.querySelector(".cesium-credit-expand-link");
      if (more) more.textContent = "Data attribution";
      const scene = widget.scene;
      scene.globe.baseColor = C.Color.fromCssColorString("#dce7ec");
      scene.globe.depthTestAgainstTerrain = true;
      wholeOnGround();
      scene.highDynamicRange = false;
      if (scene.sun) scene.sun.show = true;
      this._applyQuality();

      // "stationary": the camera has stopped moving.
      // "interacting" while the camera moves, and "viewpoint" with "camera" as it does, which a second view kept in step
      // with this one watches (Experience Builder's swipe on a scene).
      widget.camera.moveStart.addEventListener(() => { this.stationary = false; this.interacting = true; this._notify("stationary", false, true); this._notify("interacting", true, false); });
      widget.camera.moveEnd.addEventListener(() => {
        this.stationary = true; this.interacting = false;
        this._notify("stationary", true, false); this._notify("interacting", false, true); this._notify("camera", this.camera); this._notify("viewpoint", this.viewpoint);
      });
      widget.camera.changed.addEventListener(() => { this._notify("camera", this.camera); this._notify("viewpoint", this.viewpoint); });
      widget.camera.percentageChanged = 0.05;

      this._handler = new C.ScreenSpaceEventHandler(scene.canvas);
      this._clicks = this._clicks || new Set();
      this._handler.setInputAction(e => this._click(e.position), C.ScreenSpaceEventType.LEFT_CLICK);
      // The pointer over the scene and its leaving it, as the SDK's view says them (`view.on("pointer-move", …)`).
      this._handler.setInputAction(e => this.emit("pointer-move", { x: e.endPosition.x, y: e.endPosition.y }), C.ScreenSpaceEventType.MOUSE_MOVE);
      scene.canvas.addEventListener("pointerleave", e => this.emit("pointer-leave", { x: e.offsetX, y: e.offsetY }));
      this.popup = new ScenePopup(this);
      if (this._clip) this.clippingArea = this._clip;
      this._applyNavigation({ wheel: this.navigation.mouseWheelZoomEnabled, touch: this.navigation.browserTouchPanEnabled });

      // The document.
      await this._applyBasemap();
      await this._applyGround();
      this.environment.read(this.map.initialViewProperties.environment || {});
      for (const layer of this.map.layers) this._draw(layer);
      this._listenLayers(this.map.layers);
      this.map.watch("basemap", () => this._applyBasemap());

      this._draw(this.graphics);
      const vp = this._startCamera ? { camera: this._startCamera } : this.map.initialViewProperties.viewpoint;
      if (vp && (vp.camera || vp.targetGeometry)) await this.goTo(vp, { animate: false }).catch(() => {});
      else widget.camera.setView({ destination: C.Cartesian3.fromDegrees(15, 30, 2.2e7) });
      scene.requestRender();
      return this;
    }

    _applyQuality() {
      const w = this.engine;
      if (!w) return;
      const q = QUALITY[this._quality] || QUALITY.medium;
      w.scene.globe.maximumScreenSpaceError = q.globe;
      w.resolutionScale = q.scale;
      for (const v of this._views.values()) if (v.tileset) v.tileset.maximumScreenSpaceError = q.tiles;
      w.scene.requestRender();
    }

    // ------------------------------------------------------------- basemap and ground

    async _applyBasemap() {
      const w = this.engine;
      if (!w) return;
      for (const l of this._basemapLayers || []) w.imageryLayers.remove(l, true);
      this._basemapLayers = [];
      const basemap = this.map.basemap;
      if (!basemap) { w.scene.requestRender(); return; }
      let index = 0;
      for (const layer of basemap.baseLayers) {
        if (layer.visible === false) continue;
        const provider = await this._imageryFor(layer).catch(e => { console.warn("Basemap layer not drawn", layer.title, e); return null; });
        if (!provider) continue;
        const drawn = new C.ImageryLayer(provider, { alpha: layer.opacity ?? 1 });
        w.imageryLayers.add(drawn, index++);
        this._basemapLayers.push(drawn);
      }
      w.scene.requestRender();
    }

    /** An imagery provider for a tiled, image or vector tile layer, or null for a kind not drawn as imagery. */
    async _imageryFor(layer) {
      const t = layer.type;
      if (t === "open-street-map") {
        return new C.UrlTemplateImageryProvider({ url: "https://tile.openstreetmap.org/{z}/{x}/{y}.png", maximumLevel: 19, credit: "© OpenStreetMap contributors" });
      }
      if (t === "web-tile") {
        const template = String(layer.templateUrl || layer.url || "").replace("{level}", "{z}").replace("{col}", "{x}").replace("{row}", "{y}").replace("{subDomain}", "a");
        // As deep as the layer says its tiles go, and no deeper: a level past the last one is a request for a tile that
        // does not exist, and OpenStreetMap answers z20 with a 404 that carries no CORS header.
        return new C.UrlTemplateImageryProvider({ url: template, maximumLevel: webTileMaxLevel(layer, template), credit: (layer._json && layer._json.copyright) || undefined });
      }
      if (t === "vector-tile") {
        const service = String(layer.url || (layer._json && layer._json.styleUrl) || "").replace(/\/resources\/styles\/.*$/i, "");
        return vectorTileImagery(service.replace(/\/+$/, ""), layer._json && layer._json.styleUrl);
      }
      if (t === "imagery" || t === "map-image" || t === "tile" || t === "imagery-tile") {
        const op = t === "imagery" || t === "imagery-tile" ? "exportImage" : "export";
        const ruleJson = layer.rasterFunction
          ? { rasterFunction: layer.rasterFunction.functionName, rasterFunctionArguments: layer.rasterFunction.functionArguments || {} }
          : layer._json && layer._json.renderingRule;
        const mosaic = layer.mosaicRule ? (typeof layer.mosaicRule.toJSON === "function" ? layer.mosaicRule.toJSON() : layer.mosaicRule) : null;
        const rule = (ruleJson ? `&renderingRule=${encodeURIComponent(JSON.stringify(ruleJson))}` : "")
          + (mosaic && op === "exportImage" ? `&mosaicRule=${encodeURIComponent(JSON.stringify(mosaic))}` : "");
        const url = `${layer.url}/${op}?bbox={westProjected},{southProjected},{eastProjected},{northProjected}&bboxSR=3857&imageSR=3857&size={width},{height}&format=png&transparent=true${rule}&f=image`;
        return new C.UrlTemplateImageryProvider({ url: resource(url), tilingScheme: new C.WebMercatorTilingScheme(), maximumLevel: 22, hasAlphaChannel: true });
      }
      return null;
    }

    async _applyGround() {
      const w = this.engine;
      const ground = this.map.ground;
      const elevation = ground.layers.find(l => l.visible !== false && l.url);
      let terrain = null;
      if (elevation) {
        try {
          // Only a service whose tiles are heights: Cesium decodes any tile as LERC, and a picture's PNG read as heights
          // gives NaN bounds that stop the scene drawing at all (measured 2026-12-25, ADR-366 condition 2). ArcGIS asks
          // the same of an elevation layer: LERC tiles, and no cache type other than Elevation (ADR-182 §4).
          const doc = await readJson(withF(elevation.url));
          const info = doc && doc.tileInfo;
          const lerc = info && /^lerc/i.test(String(info.format || ""));
          if (!lerc || (doc.cacheType && !/^elevation$/i.test(doc.cacheType))) {
            throw new Error("the service's tiles are not heights: it is not published as an elevation surface");
          }
          terrain = await C.ArcGISTiledElevationTerrainProvider.fromUrl(resource(elevation.url));
        } catch (e) {
          console.warn("Elevation not drawn", elevation.title, e);
          this._groundError = e;
          // Said to the page, which tells the reader: the scene draws on, on the plain globe.
          this.emit("ground-error", { layer: elevation, error: e, notHeights: /not heights/.test(e && e.message) });
        }
      }
      w.terrainProvider = terrain || new C.EllipsoidTerrainProvider();
      if (terrain || !elevation) { this._groundError = null; this.emit("ground-ok", {}); }
      const g = w.scene.globe;
      if (ground.surfaceColor) g.baseColor = colour(ground.surfaceColor);
      const opacity = ground.opacity ?? 1;
      g.translucency.enabled = opacity < 1;
      g.translucency.frontFaceAlpha = opacity;
      g.translucency.backFaceAlpha = opacity;
      const under = ground.navigationConstraint && ground.navigationConstraint.type === "none";
      w.scene.screenSpaceCameraController.enableCollisionDetection = !under;
      w.scene.requestRender();
      if (!ground._watched) {
        ground._watched = true;
        ground.layers.on("change", () => this._applyGround());
      }
    }

    /** Applies a change made to `map.ground` (opacity, colour, navigation, its layers). */
    refreshGround() { return this._applyGround(); }

    // ------------------------------------------------------------- operational layers

    _listenLayers(collection) {
      collection.on("change", ({ added, removed, moved }) => {
        for (const l of removed) this._undraw(l);
        for (const l of added) this._draw(l);
        if (moved.length || added.length) this._reorderImagery();
      });
    }

    _reorderImagery() {
      const w = this.engine;
      if (!w) return;
      const order = this.map.allLayers.toArray();
      const drawn = order.map(l => this._views.get(l)).filter(v => v && v.imagery);
      for (const v of drawn) w.imageryLayers.raiseToTop(v.imagery);
      w.scene.requestRender();
    }

    /** Resolves when `layer` is drawn; rejects with the reason it cannot be. */
    whenLayerView(layer) {
      const v = this._views.get(layer);
      return v ? v.ready : Promise.reject(new Error("the layer is not in this scene"));
    }

    _draw(layer) {
      if (this._views.has(layer)) return this._views.get(layer).ready;
      const view = { layer, ready: null, parts: [], watch: null };
      this._views.set(layer, view);
      view.ready = (async () => {
        if (layer.type === "group") {
          for (const child of layer.layers) this._draw(child);
          this._listenLayers(layer.layers);
          view.watch = layer.watch(["visible", "opacity"], () => { for (const c of layer.layers) this._applyShow(c); });
          return view;
        }
        await layer.load();
        if (!this._views.has(layer)) return view;
        await this._drawParts(view);
        view.highlight = ids => this._highlight(view, ids);
        view.watch = layer.watch(["visible", "opacity"], () => this._applyShow(layer));
        if (layer.type === "graphics") view.graphicsWatch = layer.on("graphics", () => this._regraphic(view));
        view.restyle = layer.watch(["renderer", "definitionExpression", "elevationInfo", "labelingInfo", "labelsVisible", "timeExtent", "rasterFunction", "mosaicRule", "event:edits"], () => this._redraw(layer));
        this._applyShow(layer);
        this.engine.scene.requestRender();
        return view;
      })();
      view.ready.catch(() => {});
      return view.ready;
    }

    async _drawParts(view) {
      const layer = view.layer;
      const w = this.engine;
      const t = layer.type;
      if (t === "graphics") {
        const source = new C.CustomDataSource(layer.title || layer.id);
        for (const g of layer.graphics) graphicEntities(source, g, layer);
        await w.dataSources.add(source);
        view.source = source;
        return;
      }
      const q = QUALITY[this._quality] || QUALITY.medium;
      if (t === "scene" || t === "building-scene" || t === "point-cloud" || t === "integrated-mesh") {
        const provider = await C.I3SDataProvider.fromUrl(resource(layer.url, layer.customParameters), {
          name: layer.title, cesium3dTilesetOptions: { maximumScreenSpaceError: q.tiles, shadows: C.ShadowMode.ENABLED },
        });
        provider._gjsLayer = layer;
        w.scene.primitives.add(provider);
        view.i3s = provider;
        view.tilesets = collectTilesets(provider);
        view.tileset = view.tilesets[0] || null;
        for (const ts of view.tilesets) { ts._gjsLayer = layer; this._styleTileset(ts, layer); }
        return;
      }
      if (t === "integrated-mesh-3dtiles" || t === "gaussian-splat") {
        const tileset = await C.Cesium3DTileset.fromUrl(resource(layer.url, layer.customParameters), { maximumScreenSpaceError: q.tiles, shadows: C.ShadowMode.ENABLED });
        tileset._gjsLayer = layer;
        w.scene.primitives.add(tileset);
        view.tileset = tileset;
        view.tilesets = [tileset];
        return;
      }
      if (t === "voxel") throw new Error("voxel layers are not drawn by this viewer");
      if (t === "imagery" || t === "map-image" || t === "tile" || t === "imagery-tile" || t === "vector-tile" || t === "web-tile" || t === "open-street-map") {
        const provider = await this._imageryFor(layer);
        if (!provider) throw new Error("this layer cannot be drawn as an image");
        view.imagery = w.imageryLayers.addImageryProvider(provider);
        this._reorderImagery();
        return;
      }
      if (t === "elevation") {
        // An elevation layer among the operational layers is the scene's ground's: Scene Viewer puts it there.
        if (!this.map.ground.layers.includes(layer)) {
          this.map.layers.remove(layer);
          this.map.ground.layers.add(layer);
        }
        return;
      }
      if (t === "feature" || t === "csv" || t === "geojson") {
        await this._drawFeatures(view);
        return;
      }
      throw new Error(`a ${t} layer is not drawn by this viewer`);
    }

    /** Colours a scene layer's tiles by its renderer, where the renderer is one this can read per feature. */
    _styleTileset(tileset, layer) {
      const r = layer.renderer;
      if (!r || !tileset) return;
      const light = tileGlow(r);
      if (light !== tileset._gjsGlow) { tileset._gjsGlow = light; tileset.customShader = light ? new C.CustomShader({ fragmentShaderText: light }) : undefined; }
      this._applyGlow();
      if (r.type === "simple") {
        const p = paintOf(r.symbol);
        if (p.fill) tileset.style = new C.Cesium3DTileStyle({ color: `rgba(${p.fill[0]}, ${p.fill[1]}, ${p.fill[2]}, ${(p.fill[3] / 255).toFixed(3)})` });
        return;
      }
      if (r.type === "uniqueValue" && r.field1) {
        const conditions = (r.uniqueValueInfos || []).map(i => {
          const p = paintOf(i.symbol);
          const v = JSON.stringify(String(i.value));
          return [`String(\${${r.field1}}) === ${v}`, `rgba(${p.fill[0]}, ${p.fill[1]}, ${p.fill[2]}, ${(p.fill[3] / 255).toFixed(3)})`];
        });
        const d = paintOf(r.defaultSymbol);
        conditions.push(["true", r.defaultSymbol ? `rgba(${d.fill[0]}, ${d.fill[1]}, ${d.fill[2]}, ${(d.fill[3] / 255).toFixed(3)})` : "color('white')"]);
        try { tileset.style = new C.Cesium3DTileStyle({ color: { conditions } }); } catch (e) { console.warn("Renderer not applied to tiles", e); }
        return;
      }
      if (r.type === "classBreaks" && r.field) {
        const conditions = (r.classBreakInfos || []).map(i => {
          const p = paintOf(i.symbol);
          return [`Number(\${${r.field}}) <= ${Number(i.classMaxValue)}`, `rgba(${p.fill[0]}, ${p.fill[1]}, ${p.fill[2]}, ${(p.fill[3] / 255).toFixed(3)})`];
        });
        conditions.push(["true", "color('white')"]);
        try { tileset.style = new C.Cesium3DTileStyle({ color: { conditions } }); } catch (e) { console.warn("Renderer not applied to tiles", e); }
      }
    }

    /**
     * A feature layer's features, read page by page (up to MAX_SCENE_FEATURES) in degrees as GeoJSON and drawn by its renderer: points as
     * points or upright objects, lines as lines, polygons draped or extruded. Placed by `elevationInfo`: on the ground,
     * at their own heights, or above the ground by an offset.
     */
    async _drawFeatures(view) {
      const layer = view.layer;
      const w = this.engine;
      let geojson;
      if (layer.type === "geojson" || layer.type === "csv") geojson = layer._data || (layer.type === "geojson" ? await readJson(layer.url) : await csvToGeoJson(layer));
      else {
        const where = layer.definitionExpression || "1=1";
        // A time slider's window, as the layer's query takes one: `time=start,end` in epoch milliseconds.
        const time = layer.timeExtent && layer.timeExtent.start && layer.timeExtent.end ? `&time=${+layer.timeExtent.start},${+layer.timeExtent.end}` : "";
        // Page by page, as the server's own limit cuts them: a layer of 81 provinces fits in one answer, a layer of
        // 3,000 lines does not, and the first page alone left the rest of the map empty. Ordered by the object id so
        // that no feature falls between two pages; stopped at MAX_SCENE_FEATURES, past which a scene drawn as
        // entities stops answering the mouse, and the layer then says it is truncated.
        const order = layer.objectIdField ? `&orderByFields=${encodeURIComponent(layer.objectIdField)}` : "";
        const base = `${layer.queryUrl}/query?where=${encodeURIComponent(where)}&outFields=*&returnGeometry=true&returnZ=true&outSR=4326${order}${time}&f=geojson`;
        const features = [];
        let more = false;
        do {
          const page = await readJson(features.length ? `${base}&resultOffset=${features.length}` : base);
          const got = (page && page.features) || [];
          features.push(...got.slice(0, MAX_SCENE_FEATURES - features.length));
          more = !!(page && (page.exceededTransferLimit || (page.properties && page.properties.exceededTransferLimit))) && got.length > 0;
        } while (more && features.length < MAX_SCENE_FEATURES);
        geojson = { type: "FeatureCollection", features, exceededTransferLimit: more };
      }
      const source = new C.CustomDataSource(layer.title || layer.id);
      const mode = (layer.elevationInfo && layer.elevationInfo.mode) || (layer.hasZ ? "absolute-height" : "on-the-ground");
      const offset = Number(layer.elevationInfo && layer.elevationInfo.offset) || 0;
      const onGround = mode === "on-the-ground";
      const relative = mode === "relative-to-ground" || mode === "relative-to-scene";
      const heightReference = onGround ? C.HeightReference.CLAMP_TO_GROUND : relative ? C.HeightReference.RELATIVE_TO_GROUND : C.HeightReference.NONE;
      const renderer = layer.renderer;
      const label = labelOf(layer);
      const heights = await this._shapeHeights((geojson && geojson.features) || [], renderer, onGround || relative);
      for (const f of (geojson && geojson.features) || []) {
        const attributes = f.properties || {};
        const paint = applyVariables(renderer, attributes, paintOf(symbolFor(renderer, attributes)));
        if (!f.geometry) continue;
        const add = props => {
          const e = source.entities.add({ ...props, properties: attributes });
          e._gjsLayer = layer;
          e._gjsRow = attributes;
          return e;
        };
        const g = f.geometry;
        const fill = colour(paint.fill);
        const surface = paint.glow ? glowMaterial(paint.fill, paint.glow) : fill;
        const edge = paint.outline ? colour(paint.outline) : undefined;
        const text = label ? attributes[label.field] : null;
        const labelGraphics = text !== null && text !== undefined && text !== "" ? {
          text: String(text), font: `${Math.round(label.size * 1.33)}px sans-serif`, fillColor: C.Color.fromCssColorString(label.colour) || C.Color.BLACK,
          outlineColor: (label.halo && C.Color.fromCssColorString(label.halo)) || C.Color.WHITE, outlineWidth: label.halo ? 3 : 0, style: label.halo ? C.LabelStyle.FILL_AND_OUTLINE : C.LabelStyle.FILL,
          // Above the marker, however large it is; above a shape, its place is already over the shape.
          verticalOrigin: C.VerticalOrigin.BOTTOM, heightReference,
          pixelOffset: new C.Cartesian2(0, -4 - (/Point/.test(f.geometry.type) && !paint.model && !paint.object ? Math.max(2, paint.size || 0) / 2 : 0)),
        } : undefined;
        // A marker or a label as its "visibility behind objects" says: hidden behind them, faded, or always seen.
        const marked = (position, kind, graphics, mode) => {
          if (mode !== "adaptive") { add({ position, [kind]: { ...graphics, disableDepthTestDistance: mode === "hidden" ? undefined : Number.POSITIVE_INFINITY } }); return; }
          add({ position, [kind]: { ...faded(kind, graphics), disableDepthTestDistance: Number.POSITIVE_INFINITY } });
          add({ position, [kind]: graphics });
        };
        // One over a shape with a height of its own stands that high over the ground, not on it.
        const labelled = (position, raised) => { if (labelGraphics) marked(position, "label", raised && onGround ? { ...labelGraphics, heightReference: C.HeightReference.RELATIVE_TO_GROUND } : labelGraphics, label.behind || "visible"); };
        const upright = position => (paint.heading === undefined && !paint.model ? undefined
          // A model's front is glTF's +Z, which Cesium turns to the east; ArcGIS draws it to the south at heading 0.
          : C.Transforms.headingPitchRollQuaternion(position, new C.HeadingPitchRoll(C.Math.toRadians((paint.heading || 0) + (paint.model ? 90 : 0)), 0, 0)));
        const at = c => C.Cartesian3.fromDegrees(c[0], c[1], (onGround ? 0 : (Number(c[2]) || 0)) + offset);
        if (g.type === "Point" || g.type === "MultiPoint") {
          const points = g.type === "Point" ? [g.coordinates] : g.coordinates;
          for (const c of points) {
            const z = (onGround ? 0 : (Number(c[2]) || 0)) + offset;
            if (paint.model) {
              const own = heights.models.get(paint.model);
              const scale = own && own.height > 0 && paint.height > 0 ? paint.height / own.height : 1;
              const lift = !own ? 0 : paint.anchor === "bottom" ? -own.bottom * scale : paint.anchor === "center" ? -(own.bottom + own.height / 2) * scale
                : paint.anchor === "top" ? -(own.bottom + own.height) * scale : 0;
              const position = C.Cartesian3.fromDegrees(c[0], c[1], z + lift);
              add({ position, orientation: upright(position),
                model: { uri: paint.model, scale, heightReference: onGround ? C.HeightReference.RELATIVE_TO_GROUND : heightReference,
                  color: paint.tint ? fill : undefined, colorBlendMode: C.ColorBlendMode.MIX, colorBlendAmount: 0.6, shadows: C.ShadowMode.ENABLED,
                  customShader: paint.glow ? modelGlow(paint.glow) : undefined } });
              labelled(C.Cartesian3.fromDegrees(c[0], c[1], z + lift + (own ? own.bottom + own.height : 10) * scale + 1), true);
            } else if (paint.object) {
              const h = paint.height || 10;
              // An upright object stands on its point: its centre is half its height above it.
              const position = C.Cartesian3.fromDegrees(c[0], c[1], z + h / 2);
              add({ position, orientation: upright(position),
                cylinder: paint.object === "cylinder" || paint.object === "cone" || paint.object === "tetrahedron" ? { length: h, topRadius: paint.object === "cylinder" ? paint.size / 2 : 0, bottomRadius: paint.size / 2, material: surface, heightReference: onGround ? C.HeightReference.RELATIVE_TO_GROUND : heightReference } : undefined,
                box: paint.object === "cube" ? { dimensions: new C.Cartesian3(paint.size, paint.size, h), material: surface, heightReference: onGround ? C.HeightReference.RELATIVE_TO_GROUND : heightReference } : undefined,
                ellipsoid: paint.object === "sphere" || paint.object === "diamond" ? { radii: new C.Cartesian3(paint.size / 2, paint.size / 2, h / 2), material: surface, heightReference: onGround ? C.HeightReference.RELATIVE_TO_GROUND : heightReference } : undefined });
              labelled(C.Cartesian3.fromDegrees(c[0], c[1], z + h + 1), true);
            } else if (paint.picture) {
              marked(at(c), "billboard", { image: paint.picture, width: paint.size, height: paint.size, heightReference }, paint.behind || (onGround ? "visible" : "hidden"));
              labelled(at(c));
            } else {
              const behind = paint.behind || (onGround ? "visible" : "hidden"), size = Math.max(2, paint.size);
              if (onGround && behind !== "visible") marked(at(c), "billboard", { ...disc(size, fill, edge), heightReference }, behind);
              else marked(at(c), "point", { pixelSize: size, color: fill, outlineColor: edge || C.Color.WHITE, outlineWidth: edge ? 1 : 0, heightReference }, behind);
              labelled(at(c));
            }
          }
        } else if (g.type === "LineString" || g.type === "MultiLineString") {
          const lines = g.type === "LineString" ? [g.coordinates] : g.coordinates;
          for (const line of lines) {
            const path = paint.tube ? tubePath(line, c => heights.ground(c) + (onGround ? 0 : Number(c[2]) || 0) + offset + paint.tube.height / 2) : [];
            if (path.length > 1) add({ polylineVolume: { positions: path, shape: tubeShape(paint.tube), material: surface, cornerType: C.CornerType.MITERED, shadows: C.ShadowMode.ENABLED } });
            else add({ polyline: { positions: line.map(at), width: Math.max(1, paint.width), material: surface, clampToGround: onGround } });
          }
        } else if (g.type === "Polygon" || g.type === "MultiPolygon") {
          const polys = g.type === "Polygon" ? [g.coordinates] : g.coordinates;
          for (const rings of polys) {
            const hierarchy = new C.PolygonHierarchy(rings[0].map(at), rings.slice(1).map(r => new C.PolygonHierarchy(r.map(at))));
            const extruded = paint.extrude !== undefined;
            const base = onGround ? undefined : (Number(rings[0][0][2]) || 0) + offset;
            add({
              polygon: {
                hierarchy, material: surface, outline: !!edge && !onGround, outlineColor: edge,
                perPositionHeight: !onGround && !extruded && mode === "absolute-height",
                height: extruded ? (onGround ? 0 : base) : (onGround ? undefined : base),
                heightReference: extruded && onGround ? C.HeightReference.CLAMP_TO_GROUND : undefined,
                extrudedHeight: extruded ? paint.extrude + (onGround ? 0 : base || 0) : undefined,
                extrudedHeightReference: extruded && onGround ? C.HeightReference.RELATIVE_TO_GROUND : undefined,
                classificationType: onGround && !extruded ? C.ClassificationType.TERRAIN : undefined,
                shadows: C.ShadowMode.ENABLED,
              },
            });
            if (labelGraphics) {
              const ring = rings[0];
              const cx = ring.reduce((s, c) => s + c[0], 0) / ring.length;
              const cy = ring.reduce((s, c) => s + c[1], 0) / ring.length;
              labelled(C.Cartesian3.fromDegrees(cx, cy, extruded ? paint.extrude + 2 : 0), extruded);
            }
          }
        }
      }
      await w.dataSources.add(source);
      view.source = source;
      view.count = ((geojson && geojson.features) || []).length;
      view.truncated = !!(geojson && (geojson.exceededTransferLimit || (geojson.properties && geojson.properties.exceededTransferLimit)));
    }

    _applyShow(layer) {
      const v = this._views.get(layer);
      if (!v) return;
      let shown = layer.visible !== false;
      let opacity = layer.opacity ?? 1;
      for (let p = layer.parent; p; p = p.parent) { shown = shown && p.visible !== false; opacity *= p.opacity ?? 1; }
      if (v.i3s) v.i3s.show = shown;
      for (const ts of v.tilesets || []) ts.show = shown;
      if (v.tileset && opacity < 1 && !v.i3s) v.tileset.style = new C.Cesium3DTileStyle({ color: `color('white', ${opacity})` });
      if (v.imagery) { v.imagery.show = shown; v.imagery.alpha = opacity; }
      if (v.source) {
        v.source.show = shown;
        if (v._opacity !== opacity) {
          v._opacity = opacity;
          for (const e of v.source.entities.values) {
            for (const kind of ["polygon", "polyline", "polylineVolume", "point", "box", "cylinder", "ellipsoid", "model"]) {
              const g = e[kind];
              if (!g) continue;
              const key = kind === "point" || kind === "model" ? "color" : "material";
              if (kind === "model" && !g.color) { if (opacity < 1) { e._gjsAlpha = 1; g.color = C.Color.WHITE.withAlpha(opacity); g.colorBlendMode = C.ColorBlendMode.HIGHLIGHT; } continue; }
              if (g[key] && g[key]._gjsGlow) { if (e._gjsLight === undefined) e._gjsLight = g[key]; g[key] = e._gjsLight.withOpacity(opacity); continue; }
              const now = g[key] && g[key].getValue ? g[key].getValue(C.JulianDate.now()) : null;
              const base = now && (now.color || now);
              if (base && base.withAlpha) {
                if (e._gjsAlpha === undefined) e._gjsAlpha = base.alpha;
                g[key] = base.withAlpha(e._gjsAlpha * opacity);
              }
            }
          }
        }
      }
      this._applyGlow();
      this.engine.scene.requestRender();
    }

    /**
     * Light of its own (`material.emissive`) needs colours brighter than white, which the scene keeps only while it draws
     * in high dynamic range: turned on when a layer that is shown gives light, and off again when none does, so that a
     * scene without such a layer is drawn as it always was. Around that light, the scene's glow (`lighting.glow`).
     */
    _applyGlow() {
      const w = this.engine;
      if (!w || !w.scene.highDynamicRangeSupported) return;
      const shownAll = l => { for (let p = l; p; p = p.parent) if (p.visible === false) return false; return true; };
      let lit = false;
      for (const [layer] of this._views) if (!layer.layers && glows(layer.renderer) && shownAll(layer)) { lit = true; break; }
      const glow = this.environment.lighting.glow;
      w.scene.highDynamicRange = lit;
      const halo = haloOf(w.scene);
      const strength = lit && glow ? Number(glow.intensity) : 0;
      if (halo) { halo.enabled = strength > 0; halo.uniforms.contrast = 0.5 + 3 * strength; halo.uniforms.stepSize = 1 + 2 * strength; }
      this.glowing = lit;
      w.scene.requestRender();
    }

    /**
     * What a layer's shapes need before they are placed: each glTF model's own height, and, for tubes on the ground, the
     * ground's height under them — a tube is a solid and is not laid on the ground by the engine, as a line is.
     */
    async _shapeHeights(features, renderer, onGround) {
      const out = { models: new Map(), ground: () => 0 };
      const layers = symbolsOf(renderer).map(s => (s.symbolLayers || [])[0]).filter(Boolean);
      await Promise.all([...new Set(layers.filter(l => l.type === "Object" && l.resource && l.resource.href).map(l => l.resource.href))]
        .map(async href => { out.models.set(href, await modelSize(href)); }));
      if (!onGround || !layers.some(l => l.type === "Path") || this.engine.terrainProvider instanceof C.EllipsoidTerrainProvider) return out;
      const key = c => `${c[0]},${c[1]}`;
      const places = new Map();
      for (const f of features) {
        const g = f.geometry;
        for (const line of !g ? [] : g.type === "LineString" ? [g.coordinates] : g.type === "MultiLineString" ? g.coordinates : [])
          for (const c of line) if (!places.has(key(c))) places.set(key(c), C.Cartographic.fromDegrees(c[0], c[1]));
      }
      try { await C.sampleTerrain(this.engine.terrainProvider, 11, [...places.values()]); } catch { return out; }
      out.ground = c => { const p = places.get(key(c)); return p && Number.isFinite(p.height) ? p.height : 0; };
      return out;
    }

    /** A graphics layer drawn again in place, its shapes as they are now. */
    _regraphic(v) {
      if (!v.source || !this.engine) return;
      v.source.entities.suspendEvents();
      v.source.entities.removeAll();
      for (const g of v.layer.graphics) graphicEntities(v.source, g, v.layer);
      v.source.entities.resumeEvents();
      v._opacity = undefined;
      this._applyShow(v.layer);
    }

    /**
     * Features drawn in the highlight colour, by object id (or graphics, for a graphics layer), as the SDK's
     * `layerView.highlight(ids)`: answers `{ remove }`, which draws them as they were. A tiled layer is not highlighted.
     */
    _highlight(v, which) {
      const list = Array.isArray(which) ? which : [which];
      const oid = v.layer.objectIdField || "objectid";
      const wanted = new Set(list.map(x => (x && typeof x === "object" ? x : String(x))));
      const lit = [];
      const cyan = C.Color.fromCssColorString(HIGHLIGHT);
      const now = C.JulianDate.now();
      for (const e of v.source ? v.source.entities.values : []) {
        const id = e.properties && e.properties[oid] ? e.properties[oid].getValue(now) : undefined;
        if (!(wanted.has(e._gjsGraphic) || (id !== undefined && wanted.has(String(id))))) continue;
        const kept = {};
        if (e.polygon) { kept.polygon = e.polygon.material; e.polygon.material = cyan.withAlpha(0.55); }
        if (e.polyline) { kept.polyline = e.polyline.material; e.polyline.material = cyan; }
        for (const kind of ["polylineVolume", "box", "cylinder", "ellipsoid"]) if (e[kind]) { kept[kind] = e[kind].material; e[kind].material = cyan.withAlpha(0.8); }
        if (e.model) { kept.model = [e.model.color, e.model.colorBlendMode]; e.model.color = cyan; e.model.colorBlendMode = C.ColorBlendMode.MIX; }
        if (e.point) { kept.point = [e.point.outlineColor, e.point.outlineWidth]; e.point.outlineColor = cyan; e.point.outlineWidth = 3; }
        if (e.billboard) { kept.billboard = e.billboard.color; e.billboard.color = cyan; }
        lit.push([e, kept]);
      }
      this.engine && this.engine.scene.requestRender();
      return { remove: () => {
        for (const [e, kept] of lit) {
          if (kept.polygon && e.polygon) e.polygon.material = kept.polygon;
          if (kept.polyline && e.polyline) e.polyline.material = kept.polyline;
          for (const kind of ["polylineVolume", "box", "cylinder", "ellipsoid"]) if (kept[kind] && e[kind]) e[kind].material = kept[kind];
          if (kept.model && e.model) { [e.model.color, e.model.colorBlendMode] = kept.model; }
          if (kept.point && e.point) { e.point.outlineColor = kept.point[0]; e.point.outlineWidth = kept.point[1]; }
          if (kept.billboard && e.billboard) e.billboard.color = kept.billboard;
        }
        lit.length = 0;
        this.engine && this.engine.scene.requestRender();
      } };
    }

    async _redraw(layer) {
      const v = this._views.get(layer);
      if (!v) return;
      if (v.tilesets && v.tilesets.length && !v.source) { for (const ts of v.tilesets) this._styleTileset(ts, layer); this.engine.scene.requestRender(); return; }
      this._undraw(layer);
      await this._draw(layer);
    }

    _undraw(layer) {
      const v = this._views.get(layer);
      if (!v) return;
      this._views.delete(layer);
      v.graphicsWatch && v.graphicsWatch.remove();
      v.watch && v.watch.remove();
      v.restyle && v.restyle.remove();
      const w = this.engine;
      if (!w) return;
      if (v.i3s) w.scene.primitives.remove(v.i3s);
      else if (v.tileset) w.scene.primitives.remove(v.tileset);
      if (v.imagery) w.imageryLayers.remove(v.imagery, true);
      if (v.source) w.dataSources.remove(v.source, true);
      if (layer.layers) for (const c of layer.layers) this._undraw(c);
      if (this.popup.layer === layer) this.popup.close();
      this._applyGlow();
      w.scene.requestRender();
    }

    /** What is drawn for a layer: how many features, whether the answer was cut. */
    layerViewOf(layer) {
      const v = this._views.get(layer);
      return v ? { count: v.count, truncated: v.truncated, tileset: !!v.tileset } : null;
    }

    // ------------------------------------------------------------- camera

    get camera() { return this.engine ? cameraFromCesium(this.engine.camera) : null; }
    set camera(c) { const to = this.engine && c ? cameraToCesium(c) : null; if (to) this.engine.camera.setView(to); this.engine?.scene.requestRender(); }

    get viewpoint() { return viewpoint({ camera: this.camera }); }
    set viewpoint(v) { this.goTo(v, { animate: false }).catch(() => {}); }

    /** The ground the view shows, in degrees, or null when the camera looks at the sky. */
    get extent() {
      const r = this.engine && this.engine.camera.computeViewRectangle();
      if (!r) return null;
      return extent({ xmin: C.Math.toDegrees(r.west), ymin: C.Math.toDegrees(r.south), xmax: C.Math.toDegrees(r.east), ymax: C.Math.toDegrees(r.north), spatialReference: { wkid: 4326 } });
    }

    /**
     * The point the view looks at, in degrees: what is drawn at the centre of the canvas, or the ground there, or — when
     * the centre shows sky — the ground under the camera. As the SDK's `view.center`, `{ longitude, latitude, z, x, y }`.
     */
    get center() {
      const w = this.engine;
      if (!w) return null;
      const canvas = w.scene.canvas;
      const at = this.toMap({ x: canvas.clientWidth / 2, y: canvas.clientHeight / 2 });
      if (at) { delete at.cartesian; return at; }
      const c = C.Cartographic.fromCartesian(w.camera.positionWC);
      const lon = C.Math.toDegrees(c.longitude), lat = C.Math.toDegrees(c.latitude);
      return { longitude: lon, latitude: lat, z: 0, x: lon, y: lat, spatialReference: { wkid: 4326 } };
    }

    /** The scale at the centre of the view, roughly: the camera's height as ArcGIS's scale would read it. */
    get scale() {
      const c = this.engine && C.Cartographic.fromCartesian(this.engine.camera.positionWC);
      return c ? Math.max(1, c.height * 3.5) : 0;
    }

    /**
     * Moves the camera to a viewpoint ({ camera } or { targetGeometry }), a camera, an extent, a layer's extent, or
     * `{ target, tilt, heading }`. `options.animate: false` jumps; otherwise it flies for `duration` ms (default 1.2 s).
     */
    goTo(target, options = {}) {
      const w = this.engine;
      if (!w || !target) return Promise.resolve();
      const duration = options.animate === false ? 0 : (options.duration ?? 1200) / 1000;
      const fly = o => new Promise(resolve => w.camera.flyTo({ ...o, duration, complete: resolve, cancel: resolve }));
      let tilt = target.tilt;
      let heading = target.heading;
      const scale = target.scale ?? (Number.isFinite(target.zoom) ? 591657527.591555 / Math.pow(2, target.zoom) : undefined);
      let t = target.target || (target.center && !target.position ? target.center : null) || target;
      // A list — extents, geometries, graphics (Zoom to all, a route and its stops): the box around them.
      if (Array.isArray(t) && !(t.length === 2 && t.every(Number.isFinite))) {
        const boxes = t.map(x => (x && x.geometry !== undefined && !x.xmin ? x.geometry : x)).map(x => {
          const g = geometry(x) || x;
          return g && (g.type === "point" ? (() => { const d = toDegrees(g.x, g.y, g.spatialReference); return d && [d[0], d[1], d[0], d[1]]; })() : degreesOf(g.extent || g));
        }).filter(Boolean);
        if (boxes.length === 0) return Promise.resolve();
        t = { xmin: Math.min(...boxes.map(b => b[0])), ymin: Math.min(...boxes.map(b => b[1])), xmax: Math.max(...boxes.map(b => b[2])), ymax: Math.max(...boxes.map(b => b[3])), spatialReference: { wkid: 4326 } };
        // One place, or several at one place: a box of a few hundred metres around it.
        if (t.xmax - t.xmin < 0.002 && t.ymax - t.ymin < 0.002) { const cx = (t.xmin + t.xmax) / 2, cy = (t.ymin + t.ymax) / 2; t = { ...t, xmin: cx - 0.002, xmax: cx + 0.002, ymin: cy - 0.0015, ymax: cy + 0.0015 }; }
      } else if (Array.isArray(t)) {
        t = { x: t[0], y: t[1], spatialReference: { wkid: 4326 } };
      }
      if (t && t.geometry !== undefined && t.xmin === undefined && !t.rings && !t.paths && t.x === undefined) t = t.geometry;
      if (t.camera) t = t.camera;
      if (t.position && (t.heading !== undefined || t.tilt !== undefined || t.position.z !== undefined)) {
        const to = cameraToCesium(t);
        return to ? fly(to) : Promise.reject(new Error("goTo: the camera's position names no place"));
      }
      const g = t.targetGeometry ? geometry(t.targetGeometry) : geometry(t);
      const shape = g && g.type !== "point" ? g : null;
      const box = degreesOf(shape ? (shape.type === "extent" ? shape : shape.extent) : (t.xmin !== undefined ? t : null));
      if (box && scale === undefined) {
        const rect = C.Rectangle.fromDegrees(box[0], box[1], box[2], box[3]);
        if (!tilt) return fly({ destination: rect });
        const sphere = C.BoundingSphere.fromRectangle3D(rect, C.Ellipsoid.WGS84, 0);
        const range = Math.max(sphere.radius * 2.6, 200);
        return new Promise(resolve => w.camera.flyToBoundingSphere(sphere, {
          offset: new C.HeadingPitchRange(C.Math.toRadians(heading || 0), C.Math.toRadians(tilt - 90), range), duration, complete: resolve, cancel: resolve,
        }));
      }
      // A point, or a box's middle at a scale: looked at from where the camera is, unless a heading, a tilt or a scale
      // says otherwise. The rotation and the fly controller turn the camera this way, a step at a time.
      let lon, lat, z = 0;
      if (box) { lon = (box[0] + box[2]) / 2; lat = (box[1] + box[3]) / 2; }
      else if (g && g.type === "point") { const d = toDegrees(g.x, g.y, g.spatialReference); if (!d) return Promise.resolve(); [lon, lat] = d; z = g.z || 0; }
      else return Promise.resolve();
      const centre = C.Cartesian3.fromDegrees(lon, lat, z);
      const cam = w.camera;
      const range = scale !== undefined ? Math.max(50, scale / 3.5)
        : target.center || target.target ? Math.max(50, C.Cartesian3.distance(cam.positionWC, centre)) : options.height || 1500;
      const pitch = tilt !== undefined ? C.Math.toRadians(tilt - 90) : (target.center || target.target ? cam.pitch : C.Math.toRadians(-90));
      const head = heading !== undefined ? C.Math.toRadians(heading) : cam.heading;
      const offset = new C.HeadingPitchRange(head, Math.min(-0.01, pitch), range);
      if (!duration) { cam.lookAt(centre, offset); cam.lookAtTransform(C.Matrix4.IDENTITY); w.scene.requestRender(); return Promise.resolve(); }
      return new Promise(resolve => cam.flyToBoundingSphere(new C.BoundingSphere(centre, 0), { offset, duration, complete: resolve, cancel: resolve,
        easingFunction: options.easing === "linear" ? C.EasingFunction.LINEAR_NONE : undefined }));
    }

    /** The view's size in pixels, and the zoom level its scale is nearest to, as the SDK's. */
    get width() { return this.container.clientWidth; }
    get height() { return this.container.clientHeight; }
    get zoom() { const s = this.scale; return s > 0 ? Math.log2(591657527.591555 / s) : 0; }

    // ------------------------------------------------------------- screen and picking

    /** A point on the screen as { longitude, latitude, z } on the ground or on what is drawn there, or null. */
    toMap(screen) {
      const w = this.engine;
      const at = new C.Cartesian2(screen.x, screen.y);
      let cartesian = w.scene.pickPositionSupported ? w.scene.pickPosition(at) : undefined;
      if (!cartesian) {
        const ray = w.camera.getPickRay(at);
        cartesian = ray ? w.scene.globe.pick(ray, w.scene) : undefined;
      }
      if (!cartesian) return null;
      const c = C.Cartographic.fromCartesian(cartesian);
      return { longitude: C.Math.toDegrees(c.longitude), latitude: C.Math.toDegrees(c.latitude), z: c.height,
        x: C.Math.toDegrees(c.longitude), y: C.Math.toDegrees(c.latitude), spatialReference: { wkid: 4326 }, cartesian };
    }

    /** A map point (degrees, metres) on the screen, or null when it is behind the globe. */
    toScreen(point) {
      const p = C.Cartesian3.fromDegrees(point.longitude ?? point.x, point.latitude ?? point.y, point.z || 0);
      const s = C.SceneTransforms.worldToWindowCoordinates(this.engine.scene, p);
      return s ? { x: s.x, y: s.y } : null;
    }

    /** The ground's height at a point (degrees), from the terrain this scene draws; 0 where there is none. */
    async groundHeight(lon, lat) {
      const w = this.engine;
      const c = C.Cartographic.fromDegrees(lon, lat);
      try {
        const [s] = await C.sampleTerrainMostDetailed(w.terrainProvider, [c]);
        return Number.isFinite(s.height) ? s.height : 0;
      } catch { return 0; }
    }

    /**
     * What is drawn at a point on the screen: `{ results: [{ layer, attributes, mapPoint }] }`, nearest first. A scene
     * layer's attributes are read from its node the first time they are asked for.
     */
    async hitTest(screen) {
      const w = this.engine;
      const at = new C.Cartesian2(screen.x, screen.y);
      const picks = w.scene.drillPick(at, 5);
      const mapPoint = this.toMap(screen);
      const results = [];
      const seen = new Set();
      for (const p of picks) {
        if (p && p.id && p.id._gjsLayer) {
          // A feature drawn as several shapes — a marker seen faded behind a building, a label, two parts — is one answer.
          if (p.id._gjsRow && seen.has(p.id._gjsRow)) continue;
          seen.add(p.id._gjsRow);
          const props = p.id.properties ? p.id.properties.getValue(C.JulianDate.now()) : {};
          results.push(hitOf(p.id._gjsLayer, props || {}, mapPoint));
        } else if (p instanceof C.Cesium3DTileFeature || (p && p.content && p.content.tile && p.content.tile.i3sNode)) {
          // Cesium hands back an I3S building as its tile's content, not as a feature: the geometry it builds carries
          // feature ids but no property table. The node answers for the place that was clicked instead, which is how
          // Cesium's own I3S picking reads attributes.
          const feature = p instanceof C.Cesium3DTileFeature;
          const tileset = p.tileset || (p.content && p.content.tileset) || p.primitive;
          let layer = tileset && tileset._gjsLayer;
          if (!layer) for (const [l, v] of this._views) if ((v.tilesets || []).includes(tileset)) layer = l;
          const attributes = {};
          const node = p.content && p.content.tile && p.content.tile.i3sNode;
          if (node && typeof node.loadFields === "function") {
            try {
              await node.loadFields();
              const where = mapPoint && mapPoint.cartesian;
              const all = feature && node.getFieldsForFeature ? node.getFieldsForFeature(p.featureId)
                : where && node.getFieldsForPickedPosition ? node.getFieldsForPickedPosition(where) : {};
              // I3S writes an empty integer as its type's smallest value, and Cesium hands that back as it is: shown as
              // nothing, as ArcGIS shows it, not as -2147483648.
              for (const [k, val] of Object.entries(all || {})) attributes[k] = val === -2147483648 || val === -32768 ? null : val;
            } catch { /* attributes this node does not have */ }
          }
          if (feature) for (const id of p.getPropertyIds ? p.getPropertyIds() : []) if (!(id in attributes)) attributes[id] = p.getProperty(id);
          if (feature || Object.keys(attributes).length) results.push(hitOf(layer || null, attributes, mapPoint));
        }
      }
      return { results, mapPoint };
    }

    on(name, fn) {
      if (name === "click") { this._clicks.add(fn); return { remove: () => this._clicks.delete(fn) }; }
      if (/^pointer-/.test(name)) return this.watch("event:" + name, fn);
      return this.watch(name, fn);
    }

    async _click(position) {
      const event = { x: position.x, y: position.y, mapPoint: this.toMap(position), stopPropagation() { this.stopped = true; } };
      for (const fn of [...this._clicks]) { try { await fn(event); } catch (e) { console.error(e); } if (event.stopped) return; }
      if (this.popupEnabled === false || this._picking) return;
      const hit = await this.hitTest(position);
      const shown = hit.results.filter(r => r.layer && r.layer.popupEnabled !== false);
      if (shown.length) this.popup.open(shown, position); else this.popup.close();
    }

    openPopup(options) {
      if (!options || !options.features || !options.features.length) return;
      this.popup.location = options.location || null;
      this.popup.open(options.features.map(f => hitOf(f.layer, f.attributes || {}, options.location || null)));
    }
    closePopup() { this.popup.close(); }

    /** A picture of the view: `{ dataUrl, width, height }`, scaled to fit `width`×`height` when given. */
    async takeScreenshot(o = {}) {
      const w = this.engine;
      w.scene.requestRender();
      await new Promise(resolve => { const done = w.scene.postRender.addEventListener(() => { done(); resolve(); }); });
      const source = w.scene.canvas;
      const width = o.width || source.width;
      const height = o.height || Math.round(width * source.height / source.width);
      const canvas = document.createElement("canvas");
      canvas.width = width; canvas.height = height;
      const ctx = canvas.getContext("2d");
      const scale = Math.max(width / source.width, height / source.height);
      const sw = width / scale; const sh = height / scale;
      ctx.drawImage(source, (source.width - sw) / 2, (source.height - sh) / 2, sw, sh, 0, 0, width, height);
      return { dataUrl: canvas.toDataURL("image/png"), width, height };
    }

    // ------------------------------------------------------------- weather

    _weatherEffect(type, weather) {
      const w = this.engine;
      if (!w) return;
      if (this._precipitation) { w.scene.primitives.remove(this._precipitation); this._precipitation = null; }
      if (this._weatherTick) { this._weatherTick(); this._weatherTick = null; }
      if (type !== "rainy" && type !== "snowy") return;
      // Rain or snow as a particle system that follows the camera, its density read from `precipitation` (0–1).
      const snowy = type === "snowy";
      const image = document.createElement("canvas");
      image.width = snowy ? 16 : 4; image.height = snowy ? 16 : 32;
      const ctx = image.getContext("2d");
      ctx.fillStyle = snowy ? "rgba(255,255,255,0.95)" : "rgba(190,205,225,0.7)";
      if (snowy) { ctx.beginPath(); ctx.arc(8, 8, 6, 0, Math.PI * 2); ctx.fill(); } else ctx.fillRect(1, 0, 2, 32);
      const amount = Math.max(0.1, Math.min(1, Number(weather.precipitation) || 0.5));
      const system = new C.ParticleSystem({
        modelMatrix: C.Matrix4.IDENTITY, minimumSpeed: snowy ? 1 : 12, maximumSpeed: snowy ? 3 : 20,
        lifetime: snowy ? 12 : 4, emissionRate: (snowy ? 2500 : 6000) * amount, startScale: 1, endScale: 1,
        image, imageSize: new C.Cartesian2(snowy ? 6 : 2, snowy ? 6 : 18),
        emitter: new C.SphereEmitter(snowy ? 600 : 400), sizeInMeters: false,
        updateCallback: (particle) => {
          const down = C.Cartesian3.normalize(particle.position, new C.Cartesian3());
          C.Cartesian3.multiplyByScalar(down, snowy ? -0.08 : -1.2, down);
          C.Cartesian3.add(particle.position, down, particle.position);
        },
      });
      w.scene.primitives.add(system);
      this._precipitation = system;
      const follow = () => { system.modelMatrix = C.Transforms.eastNorthUpToFixedFrame(w.camera.positionWC); };
      follow();
      this._weatherTick = w.scene.preUpdate.addEventListener(follow);
      w.scene.requestRenderMode = false;
      const restore = this._weatherTick;
      this._weatherTick = () => { restore(); w.scene.requestRenderMode = true; };
    }

    /**
     * Whether left and right are the screen's in every language: a page whose own boxes are placed so — an experience or
     * an app — says it with `data-corners="fixed"`, and the view's buttons then never come over them in Arabic.
     */
    _fixedCorners() { return !!this.container.closest('[data-corners="fixed"]'); }

    /** An element in one of the view's four corners — `top-left` by default — stacked in the order added. */
    _uiAdd(el, position) {
      if (!el) return;
      const corner = /^(top|bottom)-(left|right)$/.test(position || "") ? position : position === "manual" ? "manual" : "top-left";
      this._uiBoxes = this._uiBoxes || {};
      const box = this._uiBoxes[corner] || (this._uiBoxes[corner] = (() => {
        const b = document.createElement("div");
        b.className = "gjsSceneUi";
        b.dataset.corner = corner;
        const [v, hz] = corner === "manual" ? ["top", "left"] : corner.split("-");
        b.style.cssText = `position:absolute;inset-block-${v === "top" ? "start" : "end"}:${v === "top" ? 8 : 42}px;${this._fixedCorners() ? hz : `inset-inline-${hz === "left" ? "start" : "end"}`}:8px;z-index:4;display:flex;flex-direction:column;gap:6px;align-items:${(hz === "left") !== (this._fixedCorners() && getComputedStyle(this.container).direction === "rtl") ? "flex-start" : "flex-end"}`;
        if (getComputedStyle(this.container).position === "static") this.container.style.position = "relative";
        // Before the globe, whose credits would otherwise come between two corners in the tab order (ux round 93).
        const globe = this.container.querySelector(":scope > .cesium-widget");
        if (globe) this.container.insertBefore(b, globe); else this.container.append(b);
        return b;
      })());
      box.append(el);
    }

    destroy() {
      this.popup && this.popup.close();
      this._handler && this._handler.destroy();
      if (this.engine && !this.engine.isDestroyed()) this.engine.destroy();
      this.engine = null;
    }
  }

  /** Every tileset an I3S provider draws, including a building scene layer's sublayers. */
  /** One hit, in both shapes callers read: `{ layer, attributes }` and the SDK's `{ graphic: { layer, attributes } }`. */
  function hitOf(layer, attributes, mapPoint) {
    return { type: "graphic", layer, attributes, mapPoint, graphic: { layer, attributes, getAttribute: k => attributes[k] } };
  }

  function collectTilesets(provider) {
    const out = [];
    const walk = list => { for (const l of list || []) { if (l.tileset) out.push(l.tileset); walk(l.sublayers); } };
    walk(provider.layers);
    walk(provider.sublayers);
    return [...new Set(out)];
  }

  /** The label a layer shows: one field's value (graticula.js's reading), or null. */
  function labelOf(layer) {
    if (!layer.labelsVisible || !layer.labelingInfo) return null;
    return G.labelOf(layer.labelingInfo);
  }

  /** A CSV layer's rows as GeoJSON points, from its latitude and longitude columns. */
  async function csvToGeoJson(layer) {
    const response = await fetchFor(layer.url);
    const text = await response.text();
    const rows = text.split(/\r?\n/).filter(r => r.trim());
    const split = row => { const out = []; let cur = ""; let q = false; for (const ch of row) { if (ch === '"') q = !q; else if (ch === "," && !q) { out.push(cur); cur = ""; } else cur += ch; } out.push(cur); return out; };
    const head = split(rows.shift() || "").map(h => h.trim());
    const find = names => head.findIndex(h => names.includes(h.toLowerCase()));
    const json = layer._json || {};
    const lat = json.locationInfo && json.locationInfo.latitudeFieldName ? head.indexOf(json.locationInfo.latitudeFieldName) : find(["lat", "latitude", "y", "enlem"]);
    const lon = json.locationInfo && json.locationInfo.longitudeFieldName ? head.indexOf(json.locationInfo.longitudeFieldName) : find(["lon", "lng", "long", "longitude", "x", "boylam"]);
    if (lat < 0 || lon < 0) throw new Error("the CSV has no latitude and longitude columns");
    return { type: "FeatureCollection", features: rows.map(r => split(r)).map(cells => ({
      type: "Feature", geometry: { type: "Point", coordinates: [Number(cells[lon]), Number(cells[lat])] },
      properties: Object.fromEntries(head.map((h, i) => [h, cells[i]])),
    })).filter(f => Number.isFinite(f.geometry.coordinates[0]) && Number.isFinite(f.geometry.coordinates[1])) };
  }

  /** The scene's popup: docked top right, keyboard-reachable, Previous and Next — graticula.js's 2D popup's rules. */
  class ScenePopup {
    constructor(view) {
      this.view = view;
      this.el = document.createElement("section");
      this.el.className = "gjsPopup gjsScenePopup";
      this.el.hidden = true;
      this.el.setAttribute("role", "dialog");
      this.el.setAttribute("aria-label", "Feature details");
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
      ensureCss();
    }
    get visible() { return !this.el.hidden; }
    /** The features shown, each with `layer`, `attributes` and `getObjectId()`. */
    get features() {
      return (this.found || []).map(h => ({ layer: h.layer, attributes: h.attributes,
        getObjectId: () => (h.layer && h.layer.objectIdField ? h.attributes[h.layer.objectIdField] : undefined) }));
    }
    get selectedFeatureIndex() { return this.at || 0; }
    open(found, position) {
      this.found = found;
      if (found[0] && found[0].mapPoint) this.location = found[0].mapPoint;
      this.show(0, null);
    }
    show(index, pager) {
      const n = this.found.length;
      this.at = (index + n) % n;
      const { layer, attributes } = this.found[this.at];
      this.layer = layer;
      const info = layer && layer.popupTemplate;
      const fields = info && Array.isArray(info.fieldInfos) && info.fieldInfos.some(f => f.visible !== false)
        ? info.fieldInfos.filter(f => f.visible !== false).map(f => [f.label || f.fieldName, attributes[f.fieldName]])
        : Object.entries(attributes).filter(([, v]) => typeof v !== "object" || v === null);
      const title = info && info.title ? String(info.title).replace(/\{([^}]+)\}/g, (m, k) => attributes[k] ?? "") : (layer && layer.title) || "Feature";
      this.el.innerHTML = `<header><h2>${escape(title)}</h2>${n > 1 ? `<span class="gjsCount">${this.at + 1} / ${n}</span>
          <button type="button" data-gjs="prev" aria-label="Previous feature">‹</button>
          <button type="button" data-gjs="next" aria-label="Next feature">›</button>` : ""}
        <button type="button" data-gjs="close" aria-label="Close">×</button></header>
        ${fields.length ? `<table><tbody>${fields.map(([k, v]) => `<tr><th scope="row">${escape(k)}</th><td><bdi dir="auto">${escape(v ?? "")}</bdi></td></tr>`).join("")}</tbody></table>` : "<p>(no attributes)</p>"}`;
      // Beside the column of buttons in its corner, never over it (ux round 93).
      const side = corner => { const c = this.view.container.querySelector(`:scope > .gjsSceneUi[data-corner="${corner}"]`); return c && c.children.length ? c.offsetWidth + 16 : 0; };
      const end = side("top-right"), start = side("top-left");
      if (this.view._fixedCorners && this.view._fixedCorners()) { this.el.style.insetInlineEnd = "auto"; this.el.style.right = `${end + 8}px`; } else this.el.style.insetInlineEnd = end ? `${end + 8}px` : "";
      // Nor over the other corner's column, on a narrow view.
      this.el.style.maxWidth = end || start ? `min(360px, calc(100% - ${end + start + 16}px))` : "";
      this.el.hidden = false;
      const target = (pager && this.el.querySelector(`[data-gjs="${pager}"]`)) || this.el.querySelector("[data-gjs=close]");
      requestAnimationFrame(() => (target || this.el).focus());
    }
    close(returnFocus) {
      if (this.el.hidden) return;
      this.el.hidden = true;
      this.layer = null;
      if (returnFocus) { const c = this.view.container; if (!c.hasAttribute("tabindex")) c.setAttribute("tabindex", "0"); c.focus(); }
    }
  }

  function ensureCss() {
    if (document.getElementById("gjs-scene-css")) return;
    const css = document.createElement("style");
    css.id = "gjs-scene-css";
    css.textContent = `
.cesium-widget-credits :is(.cesium-credit-textContainer,.cesium-credit-expand-link){display:inline-block;unicode-bidi:isolate;margin-inline:4px}
.gjsPopup{position:absolute;inset-block-start:8px;inset-inline-end:8px;z-index:5;max-width:min(360px,calc(100% - 16px));max-height:calc(100% - 16px);overflow:auto;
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
.cesium-widget-credits{font-size:11px;background:rgba(255,255,255,.88);color:#1f2933;padding:0 6px;text-shadow:none;border-start-end-radius:4px}
.cesium-widget .cesium-widget-credits a,.cesium-widget .cesium-widget-credits .cesium-credit-expand-link{color:#0b4aa2;display:inline-block;line-height:24px;min-height:24px;text-shadow:none;padding-block:6px}
.cesium-widget .cesium-widget-credits a:focus-visible,.cesium-widget .cesium-widget-credits .cesium-credit-expand-link:focus-visible{outline:2px solid #1565d8;outline-offset:1px}
.gjsLegendLayer{margin:0 0 12px}
.gjsLegendLayer h3{font-size:13px;margin:0 0 4px;display:flex;align-items:center;gap:6px}
.gjsLegendField{font-size:12px;margin:0 0 4px;opacity:.8}
.gjsLegendLayer ul{list-style:none;margin:0;padding:0}
.gjsLegendLayer li{display:flex;align-items:center;gap:8px;font-size:13px;padding:2px 0}
.gjsSwatch{display:inline-block;width:14px;height:14px;flex:none;border:1px solid rgba(0,0,0,.25)}`;
    document.head.append(css);
  }

  // ----------------------------------------------------------------------------- statistics for styles

  /** The values of a field with how many features have each, most first: `{ uniqueValueInfos: [{ value, count }] }`. */
  async function uniqueValues({ layer, field }) {
    if (layer.type === "csv" || layer.type === "geojson") {
      const counts = new Map();
      for (const f of (await layer._query({})).features) { const v = f.attributes[field]; counts.set(v, (counts.get(v) || 0) + 1); }
      return { uniqueValueInfos: [...counts].map(([value, count]) => ({ value, count })).sort((a, b) => b.count - a.count) };
    }
    if (TILED_3D.has(layer.type)) {
      const cached = await layer.queryCachedStatistics(field).catch(() => null);
      const values = cached && cached.stats && cached.stats.mostFrequentValues;
      return { uniqueValueInfos: (values || []).map(v => ({ value: v.value, count: v.count })) };
    }
    const body = await layer._query({ where: layer._where(), groupByFieldsForStatistics: field,
      outStatistics: JSON.stringify([{ statisticType: "count", onStatisticField: field, outStatisticFieldName: "n" }]) });
    const infos = (body.features || []).map(f => {
      const a = f.attributes || {};
      const key = Object.keys(a).find(k => k.toLowerCase() === field.toLowerCase());
      const n = Object.keys(a).find(k => k.toLowerCase() === "n");
      return { value: key ? a[key] : null, count: Number(n ? a[n] : 0) };
    });
    return { uniqueValueInfos: infos.sort((a, b) => b.count - a.count) };
  }

  /** The smallest, largest and mean of a number field: `{ min, max, avg, count }`. */
  async function summaryStatistics({ layer, field }) {
    if (TILED_3D.has(layer.type)) {
      const cached = await layer.queryCachedStatistics(field);
      const st = (cached && cached.stats) || {};
      return { min: Number(st.min), max: Number(st.max), avg: Number(st.avg), count: Number(st.count) };
    }
    return layer.queryStatistics(field);
  }

  /** Jenks natural breaks of a sorted list into `k` classes: the upper bound of each. */
  function jenks(values, k) {
    const n = values.length;
    if (n === 0) return [];
    k = Math.max(1, Math.min(k, n));
    const lower = Array.from({ length: n + 1 }, () => new Array(k + 1).fill(0));
    const variance = Array.from({ length: n + 1 }, () => new Array(k + 1).fill(Infinity));
    for (let j = 1; j <= k; j++) { lower[1][j] = 1; variance[1][j] = 0; }
    for (let l = 2; l <= n; l++) {
      let s1 = 0, s2 = 0, w = 0;
      for (let m = 1; m <= l; m++) {
        const i = l - m + 1;
        const v = values[i - 1];
        s2 += v * v; s1 += v; w++;
        const ssd = s2 - (s1 * s1) / w;
        if (i > 1) for (let j = 2; j <= k; j++) {
          if (variance[l][j] >= ssd + variance[i - 1][j - 1]) { lower[l][j] = i; variance[l][j] = ssd + variance[i - 1][j - 1]; }
        }
      }
      lower[l][1] = 1; variance[l][1] = s2 - (s1 * s1) / w;
    }
    const breaks = new Array(k);
    breaks[k - 1] = values[n - 1];
    for (let j = k, at = n; j >= 2; j--) { const id = lower[at][j] - 2; breaks[j - 2] = values[Math.max(0, id)]; at = lower[at][j] - 1; }
    return breaks;
  }

  /**
   * Classes of a number field: `{ classBreakInfos: [{ minValue, maxValue, label }] }`, by natural breaks (Jenks) over
   * up to 2,000 of its values, or equal intervals over its range for a scene layer, whose values are not read one by one.
   */
  async function classBreaks({ layer, field, numClasses = 5, classificationMethod = "natural-breaks" }) {
    const label = (a, b) => `${Number(a).toLocaleString(undefined, { maximumFractionDigits: 2 })} – ${Number(b).toLocaleString(undefined, { maximumFractionDigits: 2 })}`;
    let values = null;
    if (!TILED_3D.has(layer.type) && classificationMethod === "natural-breaks") {
      const found = await layer.queryFeatures({ where: `${field} IS NOT NULL`, outFields: [field], num: 2000 }).catch(() => null);
      values = found ? found.features.map(f => Number(f.attributes[field])).filter(Number.isFinite).sort((a, b) => a - b) : null;
    }
    if (values && values.length) {
      const uppers = [...new Set(jenks(values, numClasses))];
      let low = values[0];
      return { classBreakInfos: uppers.map(high => { const info = { minValue: low, maxValue: high, label: label(low, high) }; low = high; return info; }) };
    }
    const st = await summaryStatistics({ layer, field });
    if (!Number.isFinite(st.min) || !Number.isFinite(st.max)) return { classBreakInfos: [] };
    const step = (st.max - st.min) / numClasses || 1;
    return { classBreakInfos: Array.from({ length: numClasses }, (_, i) => ({ minValue: st.min + i * step, maxValue: i === numClasses - 1 ? st.max : st.min + (i + 1) * step,
      label: label(st.min + i * step, i === numClasses - 1 ? st.max : st.min + (i + 1) * step) })) };
  }

  // ----------------------------------------------------------------------------- the legend

  /**
   * The scene's legend: each shown layer's renderer as swatches and labels, redrawn when a layer, its look or its
   * visibility changes. Plain HTML in the container given; it draws nothing into the scene.
   */
  class Legend {
    constructor({ view, container }) {
      this.view = view;
      this.container = typeof container === "string" ? document.getElementById(container) : container;
      this._handles = [];
      this._draw = this._draw.bind(this);
      this._listen();
      this._draw();
    }
    _listen() {
      for (const h of this._handles) h.remove();
      this._handles = [this.view.map.layers.on("change", () => { this._listen(); this._draw(); })];
      for (const l of this.view.map.allLayers) this._handles.push(l.watch(["renderer", "visible", "title", "opacity"], this._draw));
    }
    _swatch(symbol, fallback) {
      const p = paintOf(symbol);
      const c = p.fill || fallback || [128, 128, 128, 255];
      const css = `rgba(${c[0]},${c[1]},${c[2]},${((c[3] ?? 255) / 255).toFixed(2)})`;
      const round = symbol && (symbol.type === "PointSymbol3D" || symbol.type === "esriSMS");
      return `<span class="gjsSwatch" style="background:${css};border-radius:${round ? "50%" : "2px"}" aria-hidden="true"></span>`;
    }
    _rows(layer) {
      const r = layer.renderer;
      if (!r) return [];
      if (r.type === "simple") {
        const rows = [[this._swatch(r.symbol), r.label || ""]];
        const ramp = (r.visualVariables || []).find(v => v.type === "colorInfo" && Array.isArray(v.stops));
        if (ramp) return ramp.stops.map(st => [this._swatch({ type: "esriSFS", color: st.color }), st.label ?? String(st.value)]);
        return rows;
      }
      if (r.type === "uniqueValue") {
        const rows = (r.uniqueValueInfos || []).map(i => [this._swatch(i.symbol), i.label ?? String(i.value)]);
        if (r.defaultSymbol) rows.push([this._swatch(r.defaultSymbol), r.defaultLabel || "Other"]);
        return rows;
      }
      if (r.type === "classBreaks") return (r.classBreakInfos || []).map(i => [this._swatch(i.symbol), i.label ?? `${i.classMinValue ?? ""} – ${i.classMaxValue}`]);
      if (Array.isArray(r.colorUniqueValueInfos)) return r.colorUniqueValueInfos.map(i => [this._swatch({ type: "esriSFS", color: i.color }), i.label || (i.values || []).join(", ")]);
      if (Array.isArray(r.stops)) return r.stops.map(st => [this._swatch({ type: "esriSFS", color: st.color }), st.label ?? String(st.value)]);
      return [];
    }
    _draw() {
      if (!this.container) return;
      const shown = this.view.map.allLayers.filter(l => l.type !== "group" && l.visible && l.listMode !== "hide").reverse();
      const parts = shown.map(l => {
        const rows = this._rows(l);
        if (rows.length === 0) return "";
        // One symbol named as its layer is: the swatch goes beside the layer's name, not under it again (ux round 93).
        if (rows.length === 1 && (!rows[0][1] || rows[0][1] === l.title)) return `<section class="gjsLegendLayer"><h3>${rows[0][0]} ${escape(l.title || "Layer")}</h3></section>`;
        const field = l.renderer && (l.renderer.field1 || l.renderer.field);
        return `<section class="gjsLegendLayer"><h3${l.title ? ' translate="no"' : ""}>${escape(l.title || "Layer")}</h3>${field ? `<p class="gjsLegendField">${escape(field)}</p>` : ""}
          <ul>${rows.map(([sw, text]) => `<li>${sw}<span>${escape(text)}</span></li>`).join("")}</ul></section>`;
      }).filter(Boolean);
      this.container.innerHTML = parts.length ? parts.join("") : `<p class="gjsLegendNone">No layer in this scene has a legend to show.</p>`;
    }
    destroy() { for (const h of this._handles) h.remove(); this._handles = []; if (this.container) this.container.innerHTML = ""; }
  }

  /** The 3D tools (graticula-scene-tools.js fills these): `new tools[key]({ view, container })`, and analyses by key. */
  const tools = S.tools || {};
  const analyses = S.analyses || {};

  Object.assign(S, {
    tools, analyses,
    uniqueValues, summaryStatistics, classBreaks, Legend, hex, rendererJson, popupJson, fieldOf, REST_FIELD_TYPE, hitOf,
    load, setToken, readJson, fetchFor, Collection, Layer, WebScene, Basemap, Slide, SceneView, Watchable,
    Graphic, GraphicsLayer, geometry, toDegrees, viewpoint, cameraObject,
    extent, reference, degreesOf, lonLat, mercator, symbolFor, paintOf, applyVariables, TYPE_OF, LAYER_TYPE, TILED_3D,
    engine: () => C,
  });
})(typeof window !== "undefined" ? window : globalThis);
