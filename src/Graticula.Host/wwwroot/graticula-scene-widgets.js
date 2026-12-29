// graticula-scene-widgets.js — the widgets a page puts beside or on a scene, drawn on graticula-scene.js (ADR-366).
//
// Experience Builder's scene widgets were written against the ArcGIS Maps SDK's modules: a widget made with
// `new Widget({ view, container })`, put on the view with `view.ui.add`, and Search, Layer List, Basemap Gallery,
// Measurement, Sketch, the 3D tools and the rest. This file gives those shapes on CesiumJS, each one a thin face over
// what Scene Viewer's own tools already do (graticula-scene-tools.js), so the two draw the same thing the same way.
// `Graticula.scene.modules` names them as the SDK's modules were named, without the `esri/` in front, which is what
// experience.js asks `sceneRequire` for.
//
// Only what Graticula's own pages use is here (ADR-366 §7: graticula.js is used inside Graticula, not offered as an
// SDK). Plain classic script, no build step (A-055). No OpenLayers or Cesium type appears in what it gives a caller.
(function (root) {
  "use strict";

  const S = root.Graticula && root.Graticula.scene;
  if (!S) return;
  const Cs = () => S.engine();
  const esc = v => String(v ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const el = x => (typeof x === "string" ? document.getElementById(x) : x || document.createElement("div"));
  const calm = () => !!(root.matchMedia && root.matchMedia("(prefers-reduced-motion: reduce)").matches);
  let ids = 0;
  const uid = p => `${p}${++ids}`;

  // ----------------------------------------------------------------------------------------------- the widget shape

  /** What every widget here has: a container, the view, `destroy()`, and settings kept as given. */
  class Widget extends S.Watchable {
    constructor(o = {}) {
      super();
      this.view = o.view || null;
      this.container = el(o.container);
      this.visibleElements = o.visibleElements || {};
      this.viewModel = { clear: () => this.clear && this.clear() };
    }
    destroy() { if (this._tool) { this._tool.destroy(); this._tool = null; } this.container.innerHTML = ""; }
  }

  /** A round button with an icon, as the view's own controls are. */
  function iconButton(label, path) {
    const b = document.createElement("button");
    b.type = "button";
    b.className = "gjsWBtn";
    b.title = label;
    b.setAttribute("aria-label", label);
    b.innerHTML = `<svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${path}</svg>`;
    return b;
  }

  /** One of Scene Viewer's tools in the container, its own panel shown whole or without its buttons (`bare`). */
  function toolIn(widget, key, o = {}, bare = false) {
    const Tool = S.tools[key];
    if (!Tool) throw new Error(`the ${key} tool is not loaded`);
    widget._tool = new Tool({ view: widget.view, container: widget.container, ...o });
    if (bare) {
      const box = widget._tool.box;
      for (const x of box.querySelectorAll(":scope > h3, :scope > .hint, :scope > .row")) x.hidden = true;
    }
    return widget._tool;
  }

  // ------------------------------------------------------------------------------------- navigation on the view

  /** Zoom in and out: the camera halfway to, or twice as far from, what it looks at. */
  class Zoom extends Widget {
    constructor(o) {
      super(o);
      this.container.classList.add("gjsWStack");
      const step = inward => {
        const cam = this.view.engine && this.view.engine.camera;
        if (!cam) return;
        const height = Cs().Cartographic.fromCartesian(cam.positionWC).height;
        if (inward) cam.zoomIn(height * 0.5); else cam.zoomOut(height);
        this.view.engine.scene.requestRender();
      };
      const plus = iconButton("Zoom in", '<path d="M12 5v14M5 12h14"/>'), minus = iconButton("Zoom out", '<path d="M5 12h14"/>');
      plus.addEventListener("click", () => step(true));
      minus.addEventListener("click", () => step(false));
      this.container.append(plus, minus);
    }
  }

  /** North: the needle turns with the camera, and a press turns the view back to north. */
  class Compass extends Widget {
    constructor(o) {
      super(o);
      const b = iconButton("Reset to north", '<path d="M12 2l4 10h-8z" fill="currentColor"/><path d="M12 22l-4-10h8z"/>');
      b.addEventListener("click", () => { const c = this.view.center; if (c) this.view.goTo({ center: [c.longitude, c.latitude], heading: 0 }, { animate: !calm() }).catch(() => {}); });
      const turn = () => { const cam = this.view.camera; if (cam) b.firstElementChild.style.transform = `rotate(${-cam.heading}deg)`; };
      this._handle = this.view.watch("camera", turn);
      turn();
      this.container.append(b);
    }
    destroy() { this._handle.remove(); super.destroy(); }
  }

  /** Whether a drag pans the view or turns it, as the SDK's navigation toggle chose. */
  class NavigationToggle extends Widget {
    constructor(o) {
      super(o);
      this.container.classList.add("gjsWStack");
      const pan = iconButton("Pan", '<path d="M12 3v18M3 12h18M12 3l-3 3M12 3l3 3M12 21l-3-3M12 21l3-3M3 12l3-3M3 12l3 3M21 12l-3-3M21 12l-3 3"/>');
      const rotate = iconButton("Rotate", '<path d="M20 12a8 8 0 1 1-3-6.2"/><path d="M20 4v4h-4"/>');
      const set = turning => {
        const control = this.view.engine && this.view.engine.scene.screenSpaceCameraController;
        if (control) {
          const T = Cs().CameraEventType;
          control.rotateEventTypes = turning ? [T.RIGHT_DRAG] : [T.LEFT_DRAG];
          control.tiltEventTypes = turning ? [T.LEFT_DRAG, T.MIDDLE_DRAG, T.PINCH, { eventType: T.LEFT_DRAG, modifier: Cs().KeyboardEventModifier.CTRL }]
            : [T.MIDDLE_DRAG, T.PINCH, { eventType: T.LEFT_DRAG, modifier: Cs().KeyboardEventModifier.CTRL }, T.RIGHT_DRAG];
        }
        pan.setAttribute("aria-pressed", String(!turning));
        rotate.setAttribute("aria-pressed", String(turning));
      };
      pan.addEventListener("click", () => set(false));
      rotate.addEventListener("click", () => set(true));
      set(false);
      this.container.append(pan, rotate);
    }
  }

  /**
   * A scene view with the SDK's default controls at its top left — zoom, the pan/rotate toggle and the compass — each
   * under its name, so a page takes one away with `view.ui.remove(name)` or all of them with `ui.components = []`.
   */
  class SceneViewWithControls extends S.SceneView {
    constructor(o = {}) {
      super(o);
      const wanted = o.ui && Array.isArray(o.ui.components) ? o.ui.components : ["zoom", "navigation-toggle", "compass"];
      const made = { zoom: Zoom, "navigation-toggle": NavigationToggle, compass: Compass };
      for (const name of wanted) if (made[name]) this.ui.add(new made[name]({ view: this, container: document.createElement("div") }), { position: "top-left", name });
    }
  }

  /** Back to where the view opened. */
  class Home extends Widget {
    constructor(o) {
      super(o);
      const start = this.view.camera ? this.view.camera.clone() : null;
      const b = iconButton("Default map view", '<path d="M3 11l9-8 9 8"/><path d="M5 10v10h14V10"/>');
      b.addEventListener("click", () => { if (start) this.view.goTo(start, { animate: !calm() }).catch(() => {}); });
      this.container.append(b);
    }
  }

  /** To where the reader is, as the browser tells it, with a dot there. */
  class Locate extends Widget {
    constructor(o) {
      super(o);
      const b = this.button = iconButton("Find my location", '<circle cx="12" cy="12" r="3"/><path d="M12 2v3M12 19v3M2 12h3M19 12h3"/><circle cx="12" cy="12" r="8"/>');
      b.addEventListener("click", () => this.locate());
      this.told = document.createElement("p");
      this.told.className = "gjsWSr";
      this.told.setAttribute("role", "status");
      this.container.append(b, this.told);
    }
    show(pos) {
      const { longitude: x, latitude: y } = pos.coords;
      if (this.dot) this.view.graphics.remove(this.dot);
      this.dot = new S.Graphic({ geometry: { type: "point", x, y, spatialReference: { wkid: 4326 } },
        symbol: { type: "simple-marker", color: [0, 120, 255, 1], size: 12, outline: { color: [255, 255, 255, 1], width: 2 } } });
      this.view.graphics.add(this.dot);
      return this.view.goTo({ center: [x, y], zoom: Math.max(this.view.zoom || 0, 16) }, { animate: !calm() }).catch(() => {});
    }
    locate() {
      if (!navigator.geolocation) return Promise.resolve();
      this.button.setAttribute("aria-busy", "true");
      const say = text => { if (this.told) this.told.textContent = text; };
      say("Finding your location…");
      return new Promise(resolve => navigator.geolocation.getCurrentPosition(
        p => { this.button.removeAttribute("aria-busy"); say("Your location is shown."); resolve(this.show(p)); },
        e => {
          this.button.removeAttribute("aria-busy");
          say(e && e.code === 1 ? "Your browser did not allow this page to read your location."
            : e && e.code === 3 ? "Finding your location took too long. Try again." : "Your location could not be found. Try again.");
          resolve();
        }, { enableHighAccuracy: true, timeout: 15000 }));
    }
    destroy() { if (this.dot) this.view.graphics.remove(this.dot); super.destroy(); }
  }

  /** Following the reader as they move: pressed once to start, again to stop. */
  class Track extends Locate {
    constructor(o) {
      super(o);
      this.button.setAttribute("aria-pressed", "false");
      this.button.title = "Follow my location";
      this.button.setAttribute("aria-label", "Follow my location");
    }
    locate() {
      if (this.watching !== undefined) { this.stop(); return Promise.resolve(); }
      if (!navigator.geolocation) return Promise.resolve();
      this.button.setAttribute("aria-pressed", "true");
      this.watching = navigator.geolocation.watchPosition(p => this.show(p), () => this.stop(), { enableHighAccuracy: true });
      return Promise.resolve();
    }
    stop() {
      if (this.watching !== undefined) navigator.geolocation.clearWatch(this.watching);
      this.watching = undefined;
      this.button.setAttribute("aria-pressed", "false");
    }
    destroy() { this.stop(); super.destroy(); }
  }

  /** The element given (the view's own by default) the whole screen, and back. */
  class Fullscreen extends Widget {
    constructor(o) {
      super(o);
      const target = o.element || this.view.container;
      const b = iconButton("Full screen", '<path d="M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5"/>');
      b.setAttribute("aria-pressed", "false");
      b.addEventListener("click", () => {
        if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
        else target.requestFullscreen().catch(() => {});
      });
      this._on = () => b.setAttribute("aria-pressed", String(document.fullscreenElement === target));
      document.addEventListener("fullscreenchange", this._on);
      this.container.append(b);
    }
    destroy() { document.removeEventListener("fullscreenchange", this._on); super.destroy(); }
  }

  /** A button that opens `content` beside it; one open at a time among those of the same `group`. */
  const expandGroups = new Map();
  class Expand extends Widget {
    constructor(o) {
      super(o);
      this.content = o.content;
      this.group = o.group || null;
      this._expanded = false;
      const label = o.expandTooltip || "Expand";
      const icons = { search: '<circle cx="11" cy="11" r="7"/><path d="M20 20l-4-4"/>', layers: '<path d="M12 3l9 5-9 5-9-5z"/><path d="M3 13l9 5 9-5"/>',
        basemap: '<path d="M3 6l6-3 6 3 6-3v15l-6 3-6-3-6 3z"/><path d="M9 3v15M15 6v15"/>', legend: '<path d="M4 6h3M4 12h3M4 18h3M10 6h10M10 12h10M10 18h10"/>',
        measure: '<path d="M3 17l14-14 4 4-14 14z"/><path d="M7 13l2 2M10 10l2 2M13 7l2 2"/>', "cursor-marquee": '<path d="M4 4h4M12 4h4M4 8v4M4 16v4h4M20 8v4"/><path d="M12 12l8 3-3 2-2 3z"/>',
        "zoom-to-object": '<rect x="4" y="4" width="16" height="16" rx="2"/><path d="M9 12h6M12 9v6"/>' };
      const b = this.button = iconButton(label, icons[o.expandIcon] || icons.layers);
      b.setAttribute("aria-expanded", "false");
      this.panel = document.createElement("div");
      this.panel.className = "gjsWPanel";
      this.panel.hidden = true;
      this.panel.id = uid("gjsExpand");
      this.panel.setAttribute("role", "group");
      this.panel.setAttribute("aria-label", label);
      b.setAttribute("aria-controls", this.panel.id);
      if (this.content) this.panel.append(this.content);
      b.addEventListener("click", () => { this.expanded = !this.expanded; });
      // Escape closes it from its button as from inside it, and the focus is left on the button.
      this.container.addEventListener("keydown", e => { if (e.key === "Escape" && this.expanded) { e.stopPropagation(); this.expanded = false; b.focus(); } });
      this.container.classList.add("gjsWExpand");
      this.container.append(b, this.panel);
      if (this.group) { if (!expandGroups.has(this.group)) expandGroups.set(this.group, new Set()); expandGroups.get(this.group).add(this); }
    }
    get expanded() { return this._expanded; }
    set expanded(open) {
      open = !!open;
      if (open === this._expanded) return;
      if (open && this.group) for (const other of expandGroups.get(this.group) || []) if (other !== this) other.expanded = false;
      this._expanded = open;
      if (open) {
        // Never wider than the view less a column of buttons and its margins on each side (ux round 93).
        const across = (this.view && this.view.container && this.view.container.clientWidth) || window.innerWidth;
        this.panel.style.maxInlineSize = `${Math.max(180, Math.min(340, across - 2 * (16 + 44 + 8)))}px`;
      }
      this.panel.hidden = !open;
      this.button.setAttribute("aria-expanded", String(open));
      this._notify("expanded", open, !open);
    }
    collapse() { this.expanded = false; }
    expand() { this.expanded = true; }
    destroy() { if (this.group && expandGroups.has(this.group)) expandGroups.get(this.group).delete(this); super.destroy(); }
  }

  // ----------------------------------------------------------------------------------------- what the scene holds

  /** The scene's layers, each with a box that shows or hides it, the top of the scene first. */
  class LayerList extends Widget {
    constructor(o) {
      super(o);
      this._handles = [];
      this._draw = this._draw.bind(this);
      this._listen();
      this._draw();
    }
    _listen() {
      for (const h of this._handles) h.remove();
      this._handles = [this.view.map.layers.on("change", () => { this._listen(); this._draw(); })];
      for (const l of this.view.map.allLayers) this._handles.push(l.watch(["visible", "title", "listMode"], this._draw));
    }
    _draw() {
      const shown = l => l.listMode !== "hide";
      const row = l => {
        const id = uid("gjsLl");
        const kids = l.layers ? l.layers.toArray().filter(shown).reverse() : [];
        return `<li><span class="gjsWCheck"><input type="checkbox" id="${id}" data-layer="${esc(l.id)}"${l.visible ? " checked" : ""}>
          <label for="${id}"><bdi translate="no" dir="auto">${esc(l.title || "Layer")}</bdi></label></span>${kids.length ? `<ul>${kids.map(row).join("")}</ul>` : ""}</li>`;
      };
      const top = this.view.map.layers.toArray().filter(shown).reverse();
      const focused = document.activeElement && this.container.contains(document.activeElement) ? document.activeElement.dataset.layer : null;
      this.container.innerHTML = top.length ? `<ul class="gjsWLayers">${top.map(row).join("")}</ul>` : `<p class="gjsWNote">This scene has no layers to list.</p>`;
      for (const box of this.container.querySelectorAll("[data-layer]")) {
        box.addEventListener("change", () => { const l = this.view.map.allLayers.find(x => String(x.id) === box.dataset.layer); if (l) l.visible = box.checked; });
        if (focused && box.dataset.layer === focused) box.focus();
      }
    }
    destroy() { for (const h of this._handles) h.remove(); super.destroy(); }
  }

  /** The basemaps given (`source`), the one drawn marked; choosing one draws it under the scene. */
  class BasemapGallery extends Widget {
    constructor(o) {
      super(o);
      this.source = (o.source && o.source.toArray ? o.source.toArray() : o.source) || [];
      this._handle = this.view.map.watch("basemap", () => this._draw());
      this._draw();
    }
    _draw() {
      const now = this.view.map.basemap;
      const same = (a, b) => !!a && !!b && JSON.stringify(a.baseLayers.map(l => l.templateUrl || l.url || l.type)) === JSON.stringify(b.baseLayers.map(l => l.templateUrl || l.url || l.type));
      if (!this.source.length) { this.container.innerHTML = `<p class="gjsWNote">No basemaps are available.</p>`; return; }
      this.container.innerHTML = `<ul class="gjsWBasemaps">${this.source.map((b, i) => `<li><button type="button" data-basemap="${i}" aria-pressed="${same(b, now)}">
        <bdi translate="no" dir="auto">${esc(b.title || "Basemap")}</bdi></button></li>`).join("")}</ul>`;
      for (const btn of this.container.querySelectorAll("[data-basemap]")) btn.addEventListener("click", () => {
        const chosen = this.source[Number(btn.dataset.basemap)];
        this.view.map.basemap = chosen.clone ? chosen.clone() : chosen;
        const again = this.container.querySelector(`[data-basemap="${btn.dataset.basemap}"]`);
        if (again) again.focus();
      });
    }
    destroy() { this._handle.remove(); super.destroy(); }
  }

  /** Search over the scene's feature layers (or the `sources` given), as Scene Viewer's search. */
  /** A layer's field that names its features: its display field, else a field called name, title or label. */
  function nameField(layer) {
    const fields = (layer && layer.fields) || [];
    const own = fields.find(f => /^(name|title|label)$/i.test(f.name)) || fields.find(f => /name/i.test(f.name) && f.type === "string");
    return own ? own.name : null;
  }

  class Search extends Widget {
    constructor(o) {
      super(o);
      const sources = o.sources && o.sources.length ? o.sources
        : this.view.map.allLayers.filter(l => l.type === "feature").map(layer => ({ layer, displayField: layer.displayField || nameField(layer) }));
      toolIn(this, "search", { sources });
    }
  }

  // ----------------------------------------------------------------------------------------------- measuring

  /** Distance or area in 3D, chosen by `activeTool` ("direct-line", "area" or null); `clear()` empties it. */
  class Measurement extends Widget {
    constructor(o) { super(o); this._active = null; }
    get activeTool() { return this._active; }
    set activeTool(kind) {
      this.clear();
      this._active = kind === "direct-line" || kind === "distance" ? "direct-line" : kind === "area" ? "area" : null;
      if (!this._active) return;
      const tool = toolIn(this, this._active === "area" ? "area" : "distance", {}, true);
      tool.measure();
    }
    clear() { if (this._tool) { this._tool.destroy(); this._tool = null; } this._active = null; }
  }

  // ------------------------------------------------------------------------------------------------ sketching

  const DEG = r => Cs().Math.toDegrees(r);
  const degrees = p => { const c = Cs().Cartographic.fromCartesian(p); return [DEG(c.longitude), DEG(c.latitude), c.height]; };

  /** A ring of `n` points `radius` metres around `[lon, lat]`, in degrees. */
  function circleRing([lon, lat], radius, n = 64) {
    const C = Cs();
    const centre = C.Cartographic.fromDegrees(lon, lat);
    const out = [];
    for (let i = 0; i <= n; i++) {
      const g = new C.EllipsoidGeodesic();
      // A point at `radius` along the bearing i·360/n, by walking a geodesic of that length from the centre.
      const bearing = (i / n) * 2 * Math.PI;
      const d = radius / 6378137;
      const la = Math.asin(Math.sin(centre.latitude) * Math.cos(d) + Math.cos(centre.latitude) * Math.sin(d) * Math.cos(bearing));
      const lo = centre.longitude + Math.atan2(Math.sin(bearing) * Math.sin(d) * Math.cos(centre.latitude), Math.cos(d) - Math.sin(centre.latitude) * Math.sin(la));
      void g;
      out.push([DEG(lo), DEG(la)]);
    }
    return out;
  }

  /**
   * Drawing a shape on the scene: `create(tool)` — point, polyline, polygon, rectangle or circle — by clicks, or by
   * points typed into `controls` where one is given; `cancel()`; and a "create" event `{ state: "complete", graphic,
   * tool }` with the shape in WGS 84, added to `layer`.
   */
  class SketchViewModel extends Widget {
    constructor(o) {
      super(o);
      this.layer = o.layer || null;
      this.controls = o.controls || null;
      this._abort = null;
      this._source = null;
    }
    _ensure() {
      if (!this._source) { this._source = new (Cs().CustomDataSource)("sketch"); this.view.engine.dataSources.add(this._source); }
      return this._source;
    }
    cancel() { if (this._abort) { this._abort.abort(); this._abort = null; } }
    async create(tool) {
      this.cancel();
      const abort = this._abort = new AbortController();
      const kind = tool === "point" ? "point" : tool === "polyline" ? "line" : tool === "polygon" ? "area" : "line";
      const max = tool === "point" ? 1 : tool === "rectangle" || tool === "circle" ? 2 : Infinity;
      let pts;
      try { pts = await S.sketch(this.view, { kind, max, signal: abort.signal, source: this._ensure(), controls: this.controls, say: this.say || null }); }
      catch { this._notify("event:create", { state: "cancel", tool }); return; }
      finally { if (this._abort === abort) this._abort = null; if (this._source) this._source.entities.removeAll(); }
      const at = pts.map(degrees);
      const sr = { wkid: 4326 };
      let geometry;
      if (tool === "point") geometry = { type: "point", x: at[0][0], y: at[0][1], z: at[0][2], spatialReference: sr };
      else if (tool === "polyline") geometry = { type: "polyline", paths: [at.map(p => [p[0], p[1]])], spatialReference: sr };
      else if (tool === "rectangle") {
        const [[x1, y1], [x2, y2]] = at;
        geometry = { type: "polygon", rings: [[[x1, y1], [x2, y1], [x2, y2], [x1, y2], [x1, y1]]], spatialReference: sr };
      } else if (tool === "circle") {
        const C = Cs();
        const r = new C.EllipsoidGeodesic(C.Cartographic.fromDegrees(at[0][0], at[0][1]), C.Cartographic.fromDegrees(at[1][0], at[1][1])).surfaceDistance;
        geometry = { type: "polygon", rings: [circleRing(at[0], r)], spatialReference: sr };
      } else geometry = { type: "polygon", rings: [[...at.map(p => [p[0], p[1]]), [at[0][0], at[0][1]]]], spatialReference: sr };
      const graphic = new S.Graphic({ geometry, symbol: tool === "point"
        ? { type: "simple-marker", color: [255, 176, 0, 1], size: 10, outline: { color: [255, 255, 255, 1], width: 1.5 } }
        : tool === "polyline" ? { type: "simple-line", color: [255, 176, 0, 1], width: 3 }
        : { type: "simple-fill", color: [255, 176, 0, 0.25], outline: { color: [255, 176, 0, 1], width: 2 } } });
      if (this.layer) this.layer.add(graphic);
      this._notify("event:create", { state: "complete", graphic, tool });
    }
    destroy() {
      this.cancel();
      if (this._source) this.view.engine.dataSources.remove(this._source, true);
      super.destroy();
    }
  }

  /** Drawing on the scene into a graphics layer: a button for each shape, and Delete all. */
  class Sketch extends Widget {
    constructor(o) {
      super(o);
      this.layer = o.layer;
      const NAMES = { point: "Point", polyline: "Line", polygon: "Polygon", rectangle: "Rectangle", circle: "Circle" };
      this.container.innerHTML = `<div class="gjsWSketch" role="group" aria-label="Draw">${Object.entries(NAMES).map(([k, v]) =>
        `<button type="button" data-tool="${k}" aria-pressed="false">${v}</button>`).join("")}<button type="button" data-clear>Delete all</button></div>
        <div data-place></div><p class="gjsWNote" role="status"></p>`;
      const says = this.container.querySelector("[role=status]");
      this.model = new SketchViewModel({ view: this.view, layer: this.layer, controls: this.container.querySelector("[data-place]") });
      this.model.say = text => { says.textContent = text; };
      const press = tool => { for (const b of this.container.querySelectorAll("[data-tool]")) b.setAttribute("aria-pressed", String(b.dataset.tool === tool)); };
      this.model.on("create", e => {
        press(null);
        says.textContent = e.state === "complete" ? "Drawn." : "Cancelled.";
      });
      for (const b of this.container.querySelectorAll("[data-tool]")) b.addEventListener("click", () => {
        const on = b.getAttribute("aria-pressed") !== "true";
        this.model.cancel();
        press(on ? b.dataset.tool : null);
        if (on) { says.textContent = b.dataset.tool === "point" ? "Click the scene to place a point." : "Click its points on the scene, or type them; then press Finish."; this.model.create(b.dataset.tool); }
      });
      this.container.querySelector("[data-clear]").addEventListener("click", () => { this.model.cancel(); this.layer.removeAll(); says.textContent = "Everything drawn is deleted."; });
    }
    destroy() { this.model.destroy(); super.destroy(); }
  }

  // ---------------------------------------------------------------------------------------------- the 3D tools

  const toolWidget = (key, extra = () => ({})) => class extends Widget {
    constructor(o) { super(o); toolIn(this, key, extra(o)); }
    clear() { if (this._tool) this._tool.clear(); }
  };
  const Daylight = toolWidget("daylight");
  const ShadowCast = toolWidget("shadow");
  const LineOfSight = toolWidget("sight");
  const Weather = toolWidget("weather");
  const Slice = toolWidget("slice");
  const ElevationProfile = toolWidget("profile");
  const CoordinateConversion = toolWidget("location");
  const BuildingExplorer = toolWidget("building", o => ({ layers: o.layers && o.layers.toArray ? o.layers.toArray() : o.layers || o.view.map.allLayers.filter(l => l.type === "building-scene") }));
  const Editor = toolWidget("edit", o => ({ layerInfos: o.layerInfos || o.view.map.allLayers.filter(l => l.type === "feature")
    .map(layer => ({ layer, enabled: !!(layer.capabilities && layer.capabilities.operations && layer.capabilities.operations.supportsEditing) })) }));

  // ------------------------------------------------------------------------------------------------- layers

  /** A layer drawn from a tile address with `{level}`, `{col}` and `{row}` in it. */
  class WebTileLayer extends S.Layer {
    constructor(o = {}) {
      super({ ...o, type: "web-tile", templateUrl: o.urlTemplate || o.templateUrl, json: { copyright: o.copyright || "" } });
    }
  }
  const typed = type => class extends S.Layer { constructor(o = {}) { super({ ...o, type }); } };
  const FeatureLayer = typed("feature");
  const GeoJSONLayer = typed("geojson");
  const CSVLayer = typed("csv");
  const ImageryLayer = typed("imagery");

  /** Layers made from an address on this server, or from a portal item. */
  const LayerModule = {
    fromArcGISServerUrl: ({ url }) => S.Layer.fromUrl(url),
    fromPortalItem: ({ portalItem }) => S.Layer.fromItem(portalItem.id, (portalItem.portal && portalItem.portal.url) || `${location.origin}/studio`),
  };

  /** A mosaic rule kept as its REST JSON, which is what an image service is sent. */
  class MosaicRule {
    constructor(json = {}) { Object.assign(this, json); }
    static fromJSON(json) { return new MosaicRule(json || {}); }
    toJSON() { return JSON.parse(JSON.stringify({ ...this })); }
    clone() { return new MosaicRule(this.toJSON()); }
  }

  // ------------------------------------------------------------------------------------------------ geometry

  const geometryJson = { fromJSON: json => S.geometry(json) };
  const symbolJson = { fromJSON: json => json };
  const viewpointModule = { fromJSON: json => S.viewpoint(json) };
  const extentModule = { fromJSON: json => S.extent(json) };

  /** Degrees to Web Mercator for points, lines, areas and extents. */
  const webMercatorUtils = {
    geographicToWebMercator(g) {
      const json = typeof g.toJSON === "function" ? g.toJSON() : { ...g };
      const m = p => { const [x, y] = S.mercator(p[0], p[1]); return [x, y, ...p.slice(2)]; };
      const out = { ...json, spatialReference: { wkid: 102100, latestWkid: 3857 } };
      if (json.x !== undefined) [out.x, out.y] = m([json.x, json.y]);
      if (json.points) out.points = json.points.map(m);
      if (json.paths) out.paths = json.paths.map(part => part.map(m));
      if (json.rings) out.rings = json.rings.map(part => part.map(m));
      if (json.xmin !== undefined) { [out.xmin, out.ymin] = m([json.xmin, json.ymin]); [out.xmax, out.ymax] = m([json.xmax, json.ymax]); }
      return S.geometry(out);
    },
  };

  /**
   * `watch(getter, callback)` — the callback hears each new value the getter gives — and `when(getter, callback)`, which
   * hears each time it becomes true. Read a few times a second: what is watched here is a widget's state, not a frame.
   */
  const reactiveUtils = {
    watch(getter, callback) {
      let last;
      try { last = getter(); } catch { last = undefined; }
      const timer = setInterval(() => {
        let now;
        try { now = getter(); } catch { return; }
        if (now !== last) { const old = last; last = now; callback(now, old); }
      }, 250);
      return { remove: () => clearInterval(timer) };
    },
    when(getter, callback) {
      let was = false;
      return reactiveUtils.watch(() => !!getter(), now => { if (now && !was) callback(); was = now; });
    },
  };

  // ------------------------------------------------------------------------------------------------- the looks

  let css = false;
  function ensureCss() {
    if (css || document.getElementById("gjsw-css")) return;
    css = true;
    const st = document.createElement("style");
    st.id = "gjsw-css";
    st.textContent = `
.gjsWBtn{display:inline-flex;align-items:center;justify-content:center;width:32px;height:32px;padding:0;border:1px solid var(--rule,#c9d2cc);border-radius:4px;background:var(--surface,#fff);color:var(--ink,#1f2933);cursor:pointer;box-shadow:0 1px 3px rgba(0,0,0,.15)}
.gjsWBtn:hover{background:var(--surface-2,#f1f4f2)}
.gjsWBtn:focus-visible{outline:2px solid var(--accent,#1565d8);outline-offset:1px}
.gjsWBtn[aria-pressed=true],.gjsWBtn[aria-expanded=true]{background:var(--accent-soft,#e3edfb);color:var(--accent-ink,#0b4aa2)}
.gjsWStack{display:flex;flex-direction:column;gap:0}
.gjsWStack .gjsWBtn+.gjsWBtn{border-top-left-radius:0;border-top-right-radius:0;margin-top:-1px}
.gjsWStack .gjsWBtn:first-child:not(:last-child){border-bottom-left-radius:0;border-bottom-right-radius:0}
.gjsWBar{background:var(--surface,#fff);color:var(--ink,#1f2933);border:1px solid var(--rule,#c9d2cc);border-radius:4px;box-shadow:0 1px 3px rgba(0,0,0,.15)}
.gjsWBar .gjsWBtn{box-shadow:none;border:0}
.gjsWExpand{position:relative;display:flex;flex-direction:column;align-items:flex-end}
.gjsWExpand>.gjsWPanel{position:absolute;inset-block-start:0;inset-inline-start:calc(100% + 6px);width:max-content;z-index:5}
[data-corner$=right] .gjsWExpand>.gjsWPanel{inset-inline-start:auto;inset-inline-end:calc(100% + 6px)}
[dir=rtl] [data-corners=fixed] [data-corner$=left] .gjsWExpand>.gjsWPanel{inset-inline-start:auto;inset-inline-end:calc(100% + 6px)}
[dir=rtl] [data-corners=fixed] [data-corner$=right] .gjsWExpand>.gjsWPanel{inset-inline-end:auto;inset-inline-start:calc(100% + 6px)}
[data-corner^=bottom] .gjsWExpand>.gjsWPanel{inset-block-start:auto;inset-block-end:0}
.gjsWSr{position:absolute;width:1px;height:1px;margin:-1px;overflow:hidden;clip:rect(0 0 0 0);white-space:nowrap;border:0}
.gjsWPanel .sc-results{list-style:none;margin:6px 0 0;padding:0}
.gjsWPanel .sc-results .linkish{display:block;width:100%;min-height:32px;text-align:start}
@media (pointer:coarse),(max-width:599px){.gjsWBtn{width:44px;height:44px}}
.gjsWPanel{min-width:min(300px,70vw);max-width:min(340px,70vw);max-height:60vh;overflow:auto;padding:10px;background:var(--surface,#fff);color:var(--ink,#1f2933);border:1px solid var(--rule,#c9d2cc);border-radius:6px;box-shadow:0 2px 8px rgba(0,0,0,.18);font-size:13px}
.gjsWLayers,.gjsWLayers ul,.gjsWBasemaps{list-style:none;margin:0;padding:0}
.gjsWLayers ul{padding-inline-start:20px}
.gjsWCheck{display:flex;align-items:center;gap:6px;min-height:32px}
.gjsWCheck input{width:18px;height:18px;margin:0}
.gjsWBasemaps button{width:100%;min-height:36px;text-align:start;margin:2px 0}
.gjsWBasemaps button[aria-pressed=true]{font-weight:600;border-color:var(--accent,#1565d8)}
.gjsWSketch{display:flex;flex-wrap:wrap;gap:6px}
.gjsWSketch button{min-height:36px}
.gjsWSketch button[aria-pressed=true]{background:var(--accent-soft,#e3edfb);border-color:var(--accent,#1565d8)}
.gjsWNote{margin:6px 0;color:var(--muted,#5b6670);font-size:12.5px}
.sc-tool .hint,.sc-tool .said{font-size:12.5px;color:var(--muted,#5b6670);margin:6px 0}
.sc-tool .said.bad{color:var(--alert,#b3261e)}
.sc-tool .row{display:flex;gap:6px;align-items:center;flex-wrap:wrap}
.sc-tool label.field{display:block;font-size:12px;color:var(--muted,#5b6670);margin:10px 0 3px}
.sc-tool input[type=text],.sc-tool input[type=search],.sc-tool input[type=date],.sc-tool select{width:100%;min-height:32px;box-sizing:border-box}
.sc-tool .sc-place .row input{flex:1 1 10em;width:auto}
.sc-tool input[type=range]{width:100%;min-height:24px}
.sc-tool dl{display:grid;grid-template-columns:auto 1fr;gap:2px 12px;margin:6px 0 0;font-variant-numeric:tabular-nums}
.sc-tool dt{color:var(--muted,#5b6670)}.sc-tool dd{margin:0}
.sc-tool fieldset{border:0;margin:0;padding:0}
.sc-tool .sc-results{list-style:none;margin:6px 0 0;padding:0}
@media (pointer:coarse){.gjsWBtn{width:44px;height:44px}.sc-tool button,.sc-tool input[type=text],.sc-tool select{min-height:44px}}`;
    document.head.append(st);
  }
  ensureCss();

  S.modules = {
    WebScene: S.WebScene, WebMap: S.WebScene, "views/SceneView": SceneViewWithControls, Basemap: S.Basemap,
    Viewpoint: viewpointModule, "geometry/Extent": extentModule, Graphic: S.Graphic, "layers/GraphicsLayer": S.GraphicsLayer,
    "layers/WebTileLayer": WebTileLayer, "layers/FeatureLayer": FeatureLayer, "layers/GeoJSONLayer": GeoJSONLayer, "layers/CSVLayer": CSVLayer,
    "layers/ImageryLayer": ImageryLayer, "layers/Layer": LayerModule, "layers/support/MosaicRule": MosaicRule,
    "geometry/support/jsonUtils": geometryJson, "symbols/support/jsonUtils": symbolJson, "geometry/support/webMercatorUtils": webMercatorUtils,
    "core/reactiveUtils": reactiveUtils, "analysis/SliceAnalysis": S.analyses.slice,
    "widgets/Zoom": Zoom, "widgets/Compass": Compass, "widgets/NavigationToggle": NavigationToggle,
    "widgets/Home": Home, "widgets/Locate": Locate, "widgets/Track": Track, "widgets/Fullscreen": Fullscreen, "widgets/Expand": Expand,
    "widgets/LayerList": LayerList, "widgets/Legend": S.Legend, "widgets/BasemapGallery": BasemapGallery, "widgets/Search": Search,
    "widgets/Measurement": Measurement, "widgets/Sketch": Sketch, "widgets/Sketch/SketchViewModel": SketchViewModel,
    "widgets/Daylight": Daylight, "widgets/ShadowCast": ShadowCast, "widgets/LineOfSight": LineOfSight, "widgets/Weather": Weather,
    "widgets/Slice": Slice, "widgets/ElevationProfile": ElevationProfile, "widgets/CoordinateConversion": CoordinateConversion,
    "widgets/BuildingExplorer": BuildingExplorer, "widgets/Editor": Editor,
  };
})(typeof window !== "undefined" ? window : globalThis);
