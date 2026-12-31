// graticula-scene-tools.js — Scene Viewer's 3D tools, drawn on CesiumJS behind graticula-scene.js (ADR-366).
//
// Each tool is made as the ArcGIS SDK's widgets were — `new Graticula.scene.tools[key]({ view, container, … })` — and
// taken down with `destroy()`; what it drew in the scene goes with it (`viewModel.clear()` empties it first). Volume,
// viewshed and dimensions are analyses (`Graticula.scene.analyses[key]`): put in `view.analyses`, placed with
// `place({ signal })`, read through `count`, `result` and `error`, and emptied with `clear()`. A slice is an analysis too,
// because a slide keeps it (`Slide.elements.analyses`), and `Graticula.scene.analysisFromJSON` makes one again from what
// a slide kept.
//
// Measurements are in metres, worked out on the WGS 84 ellipsoid: lengths along it (geodesic) and heights above it, areas
// in the plane tangent to it at the shape's centre, which for the shapes a person draws in a scene differs from the
// ellipsoid's own area by far less than a measurement's own error. Heights of the ground come from the scene's elevation
// surface, and of buildings and meshes from what is drawn of them at the most detailed level.
//
// Plain classic script, no build step, like the rest of the console (A-055). No OpenLayers or Cesium type appears in
// what this file gives a caller (build-vs-adopt Tier 2): `view.engine` is the way through for anyone who needs one.
(function (root) {
  "use strict";

  const S = root.Graticula && root.Graticula.scene;
  if (!S) return;
  const Cs = () => S.engine();

  const esc = v => String(v ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  // A true minus sign, which a screen reader says and a hyphen it may not (ux round 92, 13).
  const num = (v, digits = 1) => Number(v).toLocaleString(undefined, { maximumFractionDigits: digits, minimumFractionDigits: 0 }).replace(/^-/, "\u2212");
  // Drawn in the scene too, where the page's translation does not reach: the unit is translated here (ux round 92, 5).
  const T = (key, ...values) => (root.GraticulaI18n ? root.GraticulaI18n.t(key, ...values) : key.replace(/\{(\d+)\}/g, (_, i) => values[i]));
  const length = m => (!Number.isFinite(m) ? "—" : Math.abs(m) >= 1000 ? T("{0} km", num(m / 1000, 2)) : T("{0} m", num(m, 1)));
  const area = m2 => (!Number.isFinite(m2) ? "—" : m2 >= 1e6 ? T("{0} km²", num(m2 / 1e6, 2)) : T("{0} m²", num(m2, 0)));
  const abortError = () => { const e = new Error("Placement was cancelled."); e.name = "AbortError"; return e; };

  /** A world position for a point on the screen: what is drawn there, or the ground. */
  function pickAt(view, position) {
    const p = view.toMap(position);
    return p ? p.cartesian : null;
  }
  const carto = p => Cs().Cartographic.fromCartesian(p);
  const deg = r => Cs().Math.toDegrees(r);

  /** The distance along the ellipsoid between two world positions, ignoring their heights. */
  function groundDistance(a, b) {
    const C = Cs();
    const g = new C.EllipsoidGeodesic(carto(a), carto(b));
    return g.surfaceDistance;
  }

  /** Positions in the plane tangent to the ellipsoid at their centre: [[east, north, up], …] in metres. */
  function local(positions) {
    const C = Cs();
    const centre = C.BoundingSphere.fromPoints(positions).center;
    const frame = C.Transforms.eastNorthUpToFixedFrame(centre);
    const inverse = C.Matrix4.inverse(frame, new C.Matrix4());
    return { frame, points: positions.map(p => { const q = C.Matrix4.multiplyByPoint(inverse, p, new C.Cartesian3()); return [q.x, q.y, q.z]; }) };
  }
  function planarArea(points) {
    let a = 0;
    for (let i = 0, j = points.length - 1; i < points.length; j = i++) a += (points[j][0] + points[i][0]) * (points[j][1] - points[i][1]);
    return Math.abs(a / 2);
  }
  function inside(x, y, ring) {
    let hit = false;
    for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) {
      const [xi, yi] = ring[i], [xj, yj] = ring[j];
      if ((yi > y) !== (yj > y) && x < ((xj - xi) * (y - yi)) / (yj - yi) + xi) hit = !hit;
    }
    return hit;
  }

  /**
   * Heights at points (degrees): what is drawn there at its most detailed (a building, a mesh) where there is something,
   * the ground where there is not. Returns metres above the ellipsoid, one for each point.
   */
  async function heightsAt(view, lonLats, { ground = false } = {}) {
    const C = Cs();
    const w = view.engine;
    const cartos = lonLats.map(([lon, lat]) => C.Cartographic.fromDegrees(lon, lat));
    let terrain = cartos.map(() => 0);
    try {
      const sampled = await C.sampleTerrainMostDetailed(w.terrainProvider, cartos.map(c => c.clone()));
      terrain = sampled.map(c => (Number.isFinite(c.height) ? c.height : 0));
    } catch { /* the ellipsoid: no surface, height 0 */ }
    if (ground || !w.scene.sampleHeightSupported) return terrain;
    try {
      const objects = await w.scene.sampleHeightMostDetailed(cartos.map(c => c.clone()));
      return objects.map((c, i) => (c && Number.isFinite(c.height) && c.height > terrain[i] ? c.height : terrain[i]));
    } catch {
      return terrain;
    }
  }

  // --------------------------------------------------------------------------------------------- placing in the scene

  /**
   * Placing points in the scene: by clicking, or by typing a point into the bar shown in `controls` while placing, so a
   * keyboard places them too (ux round 92, 6). One (`max: 1`), two, or as many as the reader wants for a line or an
   * area, finished by the bar's Finish, a double click or Enter, cancelled by Escape or the signal. Resolves with the
   * world positions placed. While it runs, a click does not open a pop-up. `say` hears what the reader is told when
   * Enter finishes too early. The focus is kept on the page: a click in the scene leaves it on Finish, and once placing
   * ends it goes back to the control that began it (ux round 92, 3).
   */
  let barCount = 0;
  function sketch(view, { kind = "line", max = Infinity, signal, colour = "#ffb000", source, controls = null, say = null }) {
    const C = Cs();
    const w = view.engine;
    const least = kind === "area" ? 3 : kind === "line" ? 2 : 1;
    return new Promise((resolve, reject) => {
      if (signal && signal.aborted) { reject(abortError()); return; }
      const points = [];
      let hover = null;
      const back = document.activeElement;
      const handler = new C.ScreenSpaceEventHandler(w.scene.canvas);
      const keepRender = w.scene.requestRenderMode;
      w.scene.requestRenderMode = false;
      view._picking = true;
      const col = C.Color.fromCssColorString(colour);
      const ds = source;
      const preview = ds.entities.add({
        polyline: { positions: new C.CallbackProperty(() => {
          const list = hover ? [...points, hover] : [...points];
          return kind === "area" && list.length > 2 ? [...list, list[0]] : list;
        }, false), width: 2, material: col, depthFailMaterial: new C.PolylineDashMaterialProperty({ color: col }) },
      });
      const dots = [];
      let bar = null;
      if (controls) {
        const id = `scPlace${++barCount}`;
        bar = document.createElement("div");
        bar.className = "sc-place";
        bar.innerHTML = `<label class="field" for="${id}">Type a point</label>
          <div class="row"><input type="text" id="${id}" dir="ltr" placeholder="39.93, 32.86" autocomplete="off" aria-describedby="${id}h">
          <button type="button" data-place="add">Add point</button>${max > 2 ? `<button type="button" class="primary" data-place="finish">Finish</button>` : ""}</div>
          <p class="hint" id="${id}h">Latitude then longitude, as decimals or as degrees, minutes and seconds with N, S, E or W.</p>`;
        controls.append(bar);
      }
      const keep = () => {
        // A click in the scene leaves the focus on the page's body: it is put where the reader goes on from.
        if (bar && (document.activeElement === document.body || document.activeElement === w.scene.canvas)) {
          (bar.querySelector("[data-place=finish]") || bar.querySelector("input")).focus();
        }
      };
      const short = () => { if (say) say(kind === "area" ? "An area needs three corners." : "A line needs two points."); };
      const finish = () => {
        if (points.length < Math.min(least, max)) { short(); return; }
        cleanup();
        resolve(points.slice());
      };
      const cancel = () => { cleanup(); reject(abortError()); };
      const add = p => {
        // A double click arrives as two clicks first: the second at the same place is not a new point.
        if (points.length && Cs().Cartesian3.distance(points[points.length - 1], p) < 0.05) return;
        points.push(p);
        dots.push(ds.entities.add({ position: p, point: { pixelSize: 7, color: col, outlineColor: C.Color.WHITE, outlineWidth: 1, disableDepthTestDistance: Number.POSITIVE_INFINITY } }));
        w.scene.requestRender();
        if (points.length >= max) finish();
      };
      const typed = async () => {
        const input = bar.querySelector("input");
        const ll = parsePoint(input.value);
        if (!ll) { if (say) say("That is not a point this can read: try 39.93, 32.86."); input.focus(); return; }
        const [h] = await heightsAt(view, [ll]);
        input.value = "";
        add(C.Cartesian3.fromDegrees(ll[0], ll[1], h));
        if (say && points.length < max) say(points.length === 1 ? "One point placed." : `Points placed: ${points.length}.`);
        if (bar && bar.isConnected) input.focus();
      };
      const onKey = e => {
        if (e.key === "Escape") { e.preventDefault(); cancel(); return; }
        if (e.key !== "Enter") return;
        // Enter in the bar's field adds the point typed there; a button's Enter is the button's own.
        if (bar && bar.contains(e.target)) { if (e.target.tagName === "INPUT") { e.preventDefault(); typed(); } return; }
        if (e.target && /^(BUTTON|INPUT|SELECT|TEXTAREA|A)$/.test(e.target.tagName)) return;
        e.preventDefault();
        finish();
      };
      function cleanup() {
        handler.destroy();
        document.removeEventListener("keydown", onKey, true);
        if (signal) signal.removeEventListener("abort", cancel);
        const hadFocus = bar && bar.contains(document.activeElement);
        if (bar) bar.remove();
        ds.entities.remove(preview);
        for (const d of dots) ds.entities.remove(d);
        view._picking = false;
        w.scene.requestRenderMode = keepRender;
        w.scene.requestRender();
        const lost = hadFocus || document.activeElement === document.body || document.activeElement === w.scene.canvas;
        if (lost && back && back.isConnected && !back.hidden && back !== document.body) setTimeout(() => { if (!back.hidden) back.focus(); }, 0);
      }
      if (bar) {
        bar.querySelector("[data-place=add]").addEventListener("click", typed);
        const done = bar.querySelector("[data-place=finish]");
        if (done) done.addEventListener("click", finish);
      }
      handler.setInputAction(e => {
        const p = pickAt(view, e.position);
        if (p) add(p);
        setTimeout(keep, 0);
      }, C.ScreenSpaceEventType.LEFT_CLICK);
      handler.setInputAction(e => { hover = pickAt(view, e.endPosition) || hover; }, C.ScreenSpaceEventType.MOUSE_MOVE);
      handler.setInputAction(() => {
        if (points.length >= least) finish();
      }, C.ScreenSpaceEventType.LEFT_DOUBLE_CLICK);
      document.addEventListener("keydown", onKey, true);
      if (signal) signal.addEventListener("abort", cancel);
    });
  }

  /** A data source of the tool's own in the view, removed with it. */
  function ownSource(view, name) {
    const C = Cs();
    const ds = new C.CustomDataSource(name);
    view.engine.dataSources.add(ds);
    return ds;
  }
  function label(C, text, position, extra = {}) {
    return { position, label: { text, font: "13px sans-serif", fillColor: C.Color.WHITE, outlineColor: C.Color.BLACK, outlineWidth: 3,
      style: C.LabelStyle.FILL_AND_OUTLINE, showBackground: true, backgroundColor: new C.Color(0.1, 0.12, 0.16, 0.75),
      pixelOffset: new C.Cartesian2(0, -12), disableDepthTestDistance: Number.POSITIVE_INFINITY, ...extra } };
  }

  /** The shape every tool has: a panel in the container, a source in the scene, and a way to take both down. */
  class Tool {
    constructor(o, name) {
      this.view = o.view;
      this.container = typeof o.container === "string" ? document.getElementById(o.container) : o.container;
      this.options = o;
      this.source = ownSource(this.view, name);
      this.box = document.createElement("div");
      this.box.className = "sc-tool sc-analysis";
      this.container.append(this.box);
      this.viewModel = { clear: () => this.clear() };
      this._abort = null;
    }
    $(sel) { return this.box.querySelector(sel); }
    say(text) {
      const s = this.$("[data-says]");
      if (!s) return;
      s.textContent = text;
      // A line of a long panel stays at its top for as long as it takes to read, then scrolls with the rest.
      s.classList.add("held");
      clearTimeout(this.saidFor);
      this.saidFor = setTimeout(() => s.classList.remove("held"), 4000);
    }
    placing() {
      this.stopPlacing();
      this._abort = new AbortController();
      return this._abort.signal;
    }
    stopPlacing() { if (this._abort) { this._abort.abort(); this._abort = null; } }
    /** Where the bar for typing points goes while placing (under the tool's buttons), and who tells the reader. */
    placeAt() {
      let at = this.$("[data-place-at]");
      if (!at) {
        at = document.createElement("div");
        at.dataset.placeAt = "";
        const row = this.$(".row");
        if (row) row.after(at); else this.box.append(at);
      }
      return { controls: at, say: text => this.say(text) };
    }
    clear() { this.stopPlacing(); this.source.entities.removeAll(); this.view.engine.scene.requestRender(); }
    destroy() {
      this.clear();
      this.view.engine.dataSources.remove(this.source, true);
      this.box.remove();
    }
  }

  // --------------------------------------------------------------------------------------------- distance and area

  /** Distance between two points: straight, along the ground, and up — the SDK's direct line measurement's three. */
  class DistanceTool extends Tool {
    constructor(o) {
      super(o, "distance");
      this.box.innerHTML = `<h3>Distance</h3>
        <p class="hint">Click two points in the scene: on the ground, a roof, a mesh. The straight distance, the distance along the ground and the difference in height are measured.</p>
        <div class="row"><button type="button" class="primary" data-act="new">New measurement</button><button type="button" data-act="clear">Clear</button></div>
        <p class="said" data-says role="status" aria-live="polite"></p><dl data-result></dl>`;
      this.$("[data-act=new]").addEventListener("click", () => this.measure());
      this.$("[data-act=clear]").addEventListener("click", () => { this.clear(); this.$("[data-result]").innerHTML = ""; this.say("Cleared."); });
    }
    async measure() {
      const C = Cs();
      this.clear();
      this.$("[data-result]").innerHTML = "";
      this.say("Click the first point, then the second.");
      let pts;
      try { pts = await sketch(this.view, { kind: "line", max: 2, signal: this.placing(), source: this.source, ...this.placeAt() }); } catch { this.say("Cancelled."); return; }
      const [a, b] = pts;
      // The heights of both ends are read from the ground and what stands on it, not from where the click met a tile:
      // on flat ground the two differ a little, and the difference was shown as a climb (ux round 92, 1).
      const [ha, hb] = await heightsAt(this.view, [a, b].map(p => { const c = carto(p); return [deg(c.longitude), deg(c.latitude)]; }));
      const ca = carto(a), cb = carto(b);
      if (Math.abs(ca.height - ha) < 1 && Math.abs(cb.height - hb) < 1) { ca.height = ha; cb.height = hb; }
      const direct = C.Cartesian3.distance(C.Cartesian3.fromRadians(ca.longitude, ca.latitude, ca.height), C.Cartesian3.fromRadians(cb.longitude, cb.latitude, cb.height));
      const horizontal = groundDistance(a, b);
      const vertical = cb.height - ca.height;
      const high = ca.height >= cb.height ? a : b;
      const corner = C.Cartesian3.fromRadians((ca.height >= cb.height ? cb : ca).longitude, (ca.height >= cb.height ? cb : ca).latitude, Math.max(ca.height, cb.height));
      const yellow = C.Color.fromCssColorString("#ffb000");
      this.source.entities.add({ polyline: { positions: [a, b], width: 3, material: yellow, depthFailMaterial: new C.PolylineDashMaterialProperty({ color: yellow }) } });
      this.source.entities.add({ polyline: { positions: [high, corner, ca.height >= cb.height ? b : a], width: 1.5, material: new C.PolylineDashMaterialProperty({ color: C.Color.WHITE }) } });
      this.source.entities.add(label(C, length(direct), C.Cartesian3.midpoint(a, b, new C.Cartesian3())));
      this.$("[data-result]").innerHTML = `<dt>Direct</dt><dd>${esc(length(direct))}</dd><dt>Horizontal</dt><dd>${esc(length(horizontal))}</dd>
        <dt>Vertical</dt><dd>${esc(vertical > 0.05 ? T("{0} up", length(vertical)) : vertical < -0.05 ? T("{0} down", length(-vertical)) : length(0))}</dd>`;
      this.say(`Measured: ${length(direct)}.`);
      this.view.engine.scene.requestRender();
    }
  }

  /** The area and perimeter of a shape drawn on the ground or on what is drawn there. */
  class AreaTool extends Tool {
    constructor(o) {
      super(o, "area");
      this.box.innerHTML = `<h3>Area</h3>
        <p class="hint">Click the corners of an area, or type them, then press Finish. Its area is measured flat, as a plan shows it, and its perimeter along the ground.</p>
        <div class="row"><button type="button" class="primary" data-act="new">New measurement</button><button type="button" data-act="clear">Clear</button></div>
        <p class="said" data-says role="status" aria-live="polite"></p><dl data-result></dl>`;
      this.$("[data-act=new]").addEventListener("click", () => this.measure());
      this.$("[data-act=clear]").addEventListener("click", () => { this.clear(); this.$("[data-result]").innerHTML = ""; this.say("Cleared."); });
    }
    async measure() {
      const C = Cs();
      this.clear();
      this.$("[data-result]").innerHTML = "";
      this.say("Click the corners, or type them; then press Finish.");
      let pts;
      try { pts = await sketch(this.view, { kind: "area", signal: this.placing(), source: this.source, ...this.placeAt() }); } catch { this.say("Cancelled."); return; }
      if (pts.length < 3) { this.say("An area needs three corners."); return; }
      const { points } = local(pts);
      const a = planarArea(points);
      let perimeter = 0;
      for (let i = 0; i < pts.length; i++) perimeter += groundDistance(pts[i], pts[(i + 1) % pts.length]);
      const blue = C.Color.fromCssColorString("#3a7bd5");
      this.source.entities.add({ polygon: { hierarchy: new C.PolygonHierarchy(pts), perPositionHeight: true, material: blue.withAlpha(0.35) } });
      this.source.entities.add({ polyline: { positions: [...pts, pts[0]], width: 2, material: blue, depthFailMaterial: new C.PolylineDashMaterialProperty({ color: blue }) } });
      this.source.entities.add(label(C, area(a), C.BoundingSphere.fromPoints(pts).center));
      this.$("[data-result]").innerHTML = `<dt>Area</dt><dd>${esc(area(a))}</dd><dt>Perimeter</dt><dd>${esc(length(perimeter))}</dd>`;
      this.say(`Measured: ${area(a)}.`);
      this.view.engine.scene.requestRender();
    }
  }

  // --------------------------------------------------------------------------------------------- line of sight

  /** Whether an observer sees each target: a line green to where the view is blocked, red beyond it. */
  class LineOfSightTool extends Tool {
    constructor(o) {
      super(o, "sight");
      this.eye = 1.6;
      this.box.innerHTML = `<h3>Line of sight</h3>
        <p class="hint">Click where the observer stands, then each target. A line is green as far as the observer sees and red where something is in the way. The observer's eye is ${esc(length(this.eye))} above the point.</p>
        <div class="row"><button type="button" class="primary" data-act="new">New analysis</button><button type="button" data-act="done" hidden>Done</button><button type="button" data-act="clear">Clear</button></div>
        <p class="said" data-says role="status" aria-live="polite"></p><dl data-result></dl>`;
      this.$("[data-act=new]").addEventListener("click", () => this.run());
      this.$("[data-act=done]").addEventListener("click", () => this.stopPlacing());
      this.$("[data-act=clear]").addEventListener("click", () => { this.clear(); this.$("[data-result]").innerHTML = ""; this.say("Cleared."); });
    }
    async run() {
      const C = Cs();
      this.clear();
      this.$("[data-result]").innerHTML = "";
      const signal = this.placing();
      this.$("[data-act=done]").hidden = false;
      this.say("Click where the observer stands.");
      let observer;
      try { [observer] = await sketch(this.view, { kind: "point", max: 1, signal, source: this.source, ...this.placeAt() }); } catch { this.$("[data-act=done]").hidden = true; this.say("Cancelled."); return; }
      // Standing on the height read there, as the targets are judged against heights read (ux round 92, 1).
      const co = carto(observer);
      const [ho] = await heightsAt(this.view, [[deg(co.longitude), deg(co.latitude)]]);
      const eye = C.Cartesian3.fromRadians(co.longitude, co.latitude, ho + this.eye);
      this.source.entities.add({ position: eye, point: { pixelSize: 9, color: C.Color.fromCssColorString("#0072b2"), outlineColor: C.Color.WHITE, outlineWidth: 2, disableDepthTestDistance: Number.POSITIVE_INFINITY } });
      let seen = 0, hidden = 0;
      this.say("Click a target. Done when you have enough.");
      while (!signal.aborted) {
        let target;
        try { [target] = await sketch(this.view, { kind: "point", max: 1, signal, source: this.source, ...this.placeAt() }); } catch { break; }
        const blocked = await this.blocker(eye, target);
        const green = C.Color.fromCssColorString("#009e73"), red = C.Color.fromCssColorString("#d55e00");
        if (blocked) {
          this.source.entities.add({ polyline: { positions: [eye, blocked], width: 3, material: green } });
          this.source.entities.add({ polyline: { positions: [blocked, target], width: 3, material: red, depthFailMaterial: red } });
          hidden++;
        } else {
          this.source.entities.add({ polyline: { positions: [eye, target], width: 3, material: green, depthFailMaterial: green } });
          seen++;
        }
        this.source.entities.add({ position: target, point: { pixelSize: 7, color: blocked ? red : green, disableDepthTestDistance: Number.POSITIVE_INFINITY } });
        this.$("[data-result]").innerHTML = `<dt>Seen</dt><dd>${seen}</dd><dt>Hidden</dt><dd>${hidden}</dd>`;
        this.say(blocked ? "That target is hidden." : "That target is seen.");
        this.view.engine.scene.requestRender();
      }
      this.$("[data-act=done]").hidden = true;
      // Ended with Done: what was found is said, not the last instruction (ux round 92, 11).
      this.say(T("Stopped: {0} seen, {1} hidden.", seen, hidden));
      this.$("[data-act=new]").focus();
    }
    /**
     * The first thing between the eye and the target, or null when the target is seen: the line walked in 120 steps,
     * each against the height of the ground and what stands on it there, read as volume and viewshed read heights. A
     * ray picked against the drawn tiles met the flat ground before every target, whose tiles are drawn a little above
     * or below the heights read (ux round 92, 1).
     */
    async blocker(eye, target) {
      const C = Cs();
      const ce = carto(eye), ct = carto(target);
      const [ht] = await heightsAt(this.view, [[deg(ct.longitude), deg(ct.latitude)]]);
      const end = C.Cartesian3.fromRadians(ct.longitude, ct.latitude, ht);
      const steps = 120, geo = new C.EllipsoidGeodesic(ce, ct), along = [];
      for (let i = 1; i < steps; i++) {
        const f = i / steps;
        const c = geo.interpolateUsingFraction(f);
        along.push({ f, lon: deg(c.longitude), lat: deg(c.latitude) });
      }
      const ground = await heightsAt(this.view, along.map(a => [a.lon, a.lat]));
      const he = ce.height, full = C.Cartesian3.distance(eye, end);
      for (let i = 0; i < along.length; i++) {
        const { f, lon, lat } = along[i];
        // The line's height there, over the curve of the ellipsoid, which the straight line between two heights
        // leaves out: at 4 km it is a metre.
        const d = full * f, drop = (d * (full - d)) / (2 * 6371008.8);
        const line = he + (ht - he) * f - drop;
        // Within a metre of the target is the target, not in front of it.
        if (full - d < 1) break;
        if (ground[i] > line + 0.25) return C.Cartesian3.fromDegrees(lon, lat, ground[i]);
      }
      return null;
    }
  }

  // --------------------------------------------------------------------------------------------- slice

  /**
   * A slice: an upright plane through a point, facing the camera as it was placed, that cuts away what is in front of it
   * — buildings, meshes, the ground — to look inside. Kept in a slide's elements as `{ type: "slice", shape }`.
   */
  class SliceAnalysis extends S.Watchable {
    constructor(json = {}) {
      super();
      this.type = "slice";
      this.shape = json.shape || null;
      this.flipped = !!json.flipped;
      this._views = new Set();
    }
    clone() { return new SliceAnalysis(this.toJSON()); }
    toJSON() { return { type: "slice", shape: this.shape ? JSON.parse(JSON.stringify(this.shape)) : null, flipped: this.flipped || undefined }; }
    attach(view) { this._views.add(view); this._apply(view); }
    detach(view) { this._views.delete(view); this._remove(view); }
    set(shape, flipped = this.flipped) { this.shape = shape; this.flipped = flipped; for (const v of this._views) this._apply(v); this._notify("shape", shape); }
    _planes(frame) {
      const C = Cs();
      const h = C.Math.toRadians(this.shape.heading || 0);
      // The normal points away from the camera: Cesium keeps what lies on the normal's side.
      const n = new C.Cartesian3(Math.sin(h), Math.cos(h), 0);
      if (this.flipped) C.Cartesian3.negate(n, n);
      return new C.ClippingPlaneCollection({ modelMatrix: frame, planes: [new C.ClippingPlane(n, 0)], edgeWidth: 1.5, edgeColor: C.Color.fromCssColorString("#ffb000") });
    }
    _apply(view) {
      this._remove(view);
      if (!this.shape || !this.shape.position) return;
      const C = Cs();
      const p = this.shape.position;
      const at = C.Cartesian3.fromDegrees(p.x, p.y, p.z || 0);
      const enu = C.Transforms.eastNorthUpToFixedFrame(at);
      const w = view.engine;
      w.scene.globe.clippingPlanes = this._planes(enu);
      for (const v of view._views.values()) {
        for (const ts of v.tilesets || []) {
          // A tileset's planes are in its own frame: the plane's frame seen from the tileset's origin.
          const toTileset = C.Matrix4.inverse(ts.clippingPlanesOriginMatrix || C.Matrix4.IDENTITY, new C.Matrix4());
          ts.clippingPlanes = this._planes(C.Matrix4.multiply(toTileset, enu, new C.Matrix4()));
        }
      }
      w.scene.requestRender();
    }
    _remove(view) {
      const w = view.engine;
      if (!w) return;
      if (w.scene.globe.clippingPlanes) w.scene.globe.clippingPlanes = undefined;
      for (const v of view._views.values()) for (const ts of v.tilesets || []) if (ts.clippingPlanes) ts.clippingPlanes = undefined;
      w.scene.requestRender();
    }
    destroy() { for (const v of [...this._views]) this.detach(v); }
  }

  class SliceTool extends Tool {
    constructor(o) {
      super(o, "slice");
      this.analysis = new SliceAnalysis();
      this.view.analyses.add(this.analysis);
      this.box.innerHTML = `<h3>Slice</h3>
        <p class="hint">Click a point: an upright cut through it, facing you, takes away what is in front of it — walls, floors, the ground — so you can see inside. Flat features are not cut.</p>
        <div class="row"><button type="button" class="primary" data-act="new">New slice</button><button type="button" data-act="flip" disabled>Flip</button><button type="button" data-act="clear">Clear</button></div>
        <p class="said" data-says role="status" aria-live="polite"></p>`;
      this.$("[data-act=new]").addEventListener("click", () => this.place());
      this.$("[data-act=flip]").addEventListener("click", () => { this.analysis.set(this.analysis.shape, !this.analysis.flipped); this.say("The other side is cut away."); });
      this.$("[data-act=clear]").addEventListener("click", () => { this.analysis.set(null); this.$("[data-act=flip]").disabled = true; this.say("Cleared."); });
    }
    async place() {
      this.say("Click where the cut goes.");
      let p;
      try { [p] = await sketch(this.view, { kind: "point", max: 1, signal: this.placing(), source: this.source, ...this.placeAt() }); } catch { this.say("Cancelled."); return; }
      const c = carto(p);
      const heading = this.view.camera ? this.view.camera.heading : 0;
      this.analysis.set({ type: "plane", position: { x: deg(c.longitude), y: deg(c.latitude), z: c.height, spatialReference: { wkid: 4326 } }, heading, tilt: 90 }, false);
      this.$("[data-act=flip]").disabled = false;
      this.say("The slice is placed.");
    }
    clear() { super.clear(); if (this.analysis) this.analysis.set(null); }
    destroy() { super.destroy(); this.view.analyses.remove(this.analysis); this.analysis.destroy(); }
  }

  // --------------------------------------------------------------------------------------------- light and weather

  /** The local time at the camera's longitude, by whole hours, as a person reads the sun there. */
  function offsetHere(view) {
    const cam = view.camera;
    return cam ? Math.round(cam.position.x / 15) : 0;
  }
  const pad = n => String(n).padStart(2, "0");

  /** The date and time of day the sun is drawn for, and whether it casts shadows — Scene Viewer's Daylight. */
  class DaylightTool extends Tool {
    constructor(o, opts = {}) {
      super(o, "daylight");
      this.env = this.view.environment;
      this.shadowsOnly = !!opts.shadows;
      const offset = this.env.lighting.displayUTCOffset ?? offsetHere(this.view);
      this.offset = offset;
      const local = new Date(this.env.lighting.date.getTime() + offset * 3600e3);
      const minutes = local.getUTCHours() * 60 + local.getUTCMinutes();
      this.box.innerHTML = `<h3>${this.shadowsOnly ? "Shadows" : "Daylight"}</h3>
        <p class="hint">${this.shadowsOnly ? "Shadows that buildings, meshes and the ground cast at a date and time of day." : "Where the sun is at a date and time of day, and the shadows it casts."} Times are UTC${offset >= 0 ? "+" : "−"}${Math.abs(offset)}, the camera's time zone by its longitude.</p>
        <label class="field" for="dlDate">Date</label><input type="date" id="dlDate" value="${local.getUTCFullYear()}-${pad(local.getUTCMonth() + 1)}-${pad(local.getUTCDate())}">
        <label class="field" for="dlTime">Time of day <span data-time>${pad(Math.floor(minutes / 60))}:${pad(minutes % 60)}</span></label>
        <input type="range" id="dlTime" min="0" max="1439" step="5" value="${minutes}">
        <div class="row"><button type="button" data-act="play">Play the day</button></div>
        <label class="check"${this.shadowsOnly ? " hidden" : ""}><input type="checkbox" id="dlShadows" ${this.env.lighting.directShadowsEnabled || this.shadowsOnly ? "checked" : ""}> Shadows</label>
        ${this.shadowsOnly ? "" : `<label class="check"><input type="checkbox" id="dlGlow" ${this.env.lighting.glow ? "checked" : ""}> Glow effect</label>
        <div data-glow ${this.env.lighting.glow ? "" : "hidden"}><label class="field" for="dlGlowBy">Strength of the glow <span data-glow-by aria-hidden="true">${Math.round((this.env.lighting.glow ? this.env.lighting.glow.intensity : 0.5) * 100)}%</span></label>
          <input type="range" id="dlGlowBy" aria-label="Strength of the glow" aria-valuetext="${Math.round((this.env.lighting.glow ? this.env.lighting.glow.intensity : 0.5) * 100)}%" min="0" max="100" step="5" value="${Math.round((this.env.lighting.glow ? this.env.lighting.glow.intensity : 0.5) * 100)}">
          <div class="sc-ends" aria-hidden="true"><span>None</span><span>High</span></div></div>
        <p class="hint" data-glow-none ${this.view.glowing ? "hidden" : ""}>Light spreads around surfaces that give light of their own. No layer shown has any: set Glow in a layer’s style.</p>`}
        <p class="said" data-says role="status" aria-live="polite"></p>`;
      if (this.shadowsOnly && !this.env.lighting.directShadowsEnabled) { this.env.lighting.directShadowsEnabled = true; this.env.apply(); }
      const apply = () => this.apply();
      this.$("#dlDate").addEventListener("change", apply);
      this.$("#dlTime").addEventListener("input", apply);
      this.$("#dlShadows").addEventListener("change", apply);
      if (!this.shadowsOnly) {
        this.$("#dlGlow").addEventListener("change", () => { this.$("[data-glow]").hidden = !this.$("#dlGlow").checked; this.glow(); });
        this.$("#dlGlowBy").addEventListener("input", e => { this.$("[data-glow-by]").textContent = `${e.target.value}%`; e.target.setAttribute("aria-valuetext", `${e.target.value}%`); this.glow(); });
      }
      this.$("[data-act=play]").addEventListener("click", () => this.play());
    }
    apply() {
      const [y, m, d] = (this.$("#dlDate").value || "2026-06-21").split("-").map(Number);
      const minutes = Number(this.$("#dlTime").value);
      this.$("[data-time]").textContent = `${pad(Math.floor(minutes / 60))}:${pad(minutes % 60)}`;
      this.env.lighting.date = new Date(Date.UTC(y, m - 1, d, 0, minutes) - this.offset * 3600e3);
      this.env.lighting.directShadowsEnabled = this.$("#dlShadows").checked;
      this.env.lighting.displayUTCOffset = this.offset;
      this.env.apply();
    }
    glow() {
      this.env.lighting.glow = this.$("#dlGlow").checked ? { intensity: Number(this.$("#dlGlowBy").value) / 100 } : null;
      this.env.apply();
      this.$("[data-glow-none]").hidden = !!this.view.glowing;
    }
    play() {
      const button = this.$("[data-act=play]");
      if (this._timer) { clearInterval(this._timer); this._timer = null; button.textContent = "Play the day"; this.say("Stopped."); return; }
      button.textContent = "Stop";
      const slider = this.$("#dlTime");
      this._timer = setInterval(() => {
        slider.value = String((Number(slider.value) + 10) % 1440);
        this.apply();
      }, 120);
      this.say("Playing the day.");
    }
    clear() { super.clear(); if (this._timer) { clearInterval(this._timer); this._timer = null; } }
  }

  /** The weather the scene is drawn in — Scene Viewer's sunny, cloudy, rainy, snowy and foggy. */
  class WeatherTool extends Tool {
    constructor(o) {
      super(o, "weather");
      this.env = this.view.environment;
      const kinds = [["sunny", "Sunny"], ["cloudy", "Cloudy"], ["rainy", "Rainy"], ["snowy", "Snowy"], ["foggy", "Foggy"]];
      const current = this.env.weather.type || "sunny";
      this.box.innerHTML = `<h3>Weather</h3>
        <fieldset class="fields"><legend>Weather</legend>${kinds.map(([v, t]) => `<label class="check"><input type="radio" name="wxType" value="${v}" ${v === current ? "checked" : ""}> ${t}</label>`).join("")}</fieldset>
        <div data-amount><label class="field" for="wxAmount" data-amount-label></label><input type="range" id="wxAmount" min="0" max="100" step="5"></div>
        <p class="said" data-says role="status" aria-live="polite"></p>`;
      this.box.addEventListener("change", e => { if (e.target.name === "wxType") this.apply(true); });
      this.$("#wxAmount").addEventListener("input", () => this.apply(false));
      this.draw();
    }
    key(type) { return type === "cloudy" ? "cloudCover" : type === "rainy" || type === "snowy" ? "precipitation" : type === "foggy" ? "fogStrength" : null; }
    draw() {
      const type = this.env.weather.type || "sunny";
      const key = this.key(type);
      this.$("[data-amount]").hidden = !key;
      if (key) {
        this.$("[data-amount-label]").textContent = ({ cloudCover: "Cloud cover", precipitation: type === "snowy" ? "Snowfall" : "Rainfall", fogStrength: "Fog" })[key];
        this.$("#wxAmount").value = String(Math.round((this.env.weather[key] ?? 0.5) * 100));
      }
    }
    apply(typeChanged) {
      const type = this.box.querySelector("input[name=wxType]:checked").value;
      this.env.weather.type = type;
      const key = this.key(type);
      if (typeChanged) this.draw();
      else if (key) this.env.weather[key] = Number(this.$("#wxAmount").value) / 100;
      this.env.apply();
      // Said as the choice is labelled, which the page translates, not as the value kept (ux round 92, 5).
      const named = { sunny: "Sunny", cloudy: "Cloudy", rainy: "Rainy", snowy: "Snowy", foggy: "Foggy" }[type] || type;
      this.say(T("Weather: {0}.", T(named)));
    }
  }

  // --------------------------------------------------------------------------------------------- elevation profile

  /** The heights along a line drawn in the scene: the ground's, and what is drawn on it where that differs. */
  class ProfileTool extends Tool {
    constructor(o) {
      super(o, "profile");
      this.box.innerHTML = `<h3>Elevation profile</h3>
        <p class="hint">Click points along a line, or type them, then press Finish. The heights along it are drawn below: the ground, and buildings and meshes where they stand on it.</p>
        <div class="row"><button type="button" class="primary" data-act="new">New profile</button><button type="button" data-act="clear">Clear</button></div>
        <p class="said" data-says role="status" aria-live="polite"></p><div data-chart></div><dl data-result></dl>`;
      this.$("[data-act=new]").addEventListener("click", () => this.run());
      this.$("[data-act=clear]").addEventListener("click", () => { this.clear(); this.$("[data-chart]").innerHTML = ""; this.$("[data-result]").innerHTML = ""; this.say("Cleared."); });
    }
    async run() {
      const C = Cs();
      this.clear();
      this.$("[data-chart]").innerHTML = "";
      this.$("[data-result]").innerHTML = "";
      this.say("Click points along the line, or type them; then press Finish.");
      let pts;
      try { pts = await sketch(this.view, { kind: "line", signal: this.placing(), source: this.source, ...this.placeAt() }); } catch { this.say("Cancelled."); return; }
      this.say("Reading the heights…");
      // Points along the line, evenly by distance: 200 in all.
      const legs = [];
      let total = 0;
      for (let i = 1; i < pts.length; i++) { const d = groundDistance(pts[i - 1], pts[i]); legs.push(d); total += d; }
      const n = 200;
      const samples = [];
      for (let k = 0; k <= n; k++) {
        let at = (total * k) / n, i = 0;
        while (i < legs.length - 1 && at > legs[i]) { at -= legs[i]; i++; }
        const g = new C.EllipsoidGeodesic(carto(pts[i]), carto(pts[i + 1]));
        const c = g.interpolateUsingSurfaceDistance(Math.min(at, legs[i]));
        samples.push({ d: (total * k) / n, lon: deg(c.longitude), lat: deg(c.latitude) });
      }
      const lonLats = samples.map(s => [s.lon, s.lat]);
      const [ground, drawn] = await Promise.all([heightsAt(this.view, lonLats, { ground: true }), heightsAt(this.view, lonLats)]);
      const yellow = C.Color.fromCssColorString("#ffb000");
      this.source.entities.add({ polyline: { positions: samples.map((s, i) => C.Cartesian3.fromDegrees(s.lon, s.lat, drawn[i] + 0.5)), width: 3, material: yellow } });
      this.chart(samples.map(s => s.d), ground, drawn);
      let gain = 0, loss = 0;
      for (let i = 1; i < ground.length; i++) { const d = ground[i] - ground[i - 1]; if (d > 0) gain += d; else loss -= d; }
      this.$("[data-result]").innerHTML = `<dt>Length</dt><dd>${esc(length(total))}</dd>
        <dt>Lowest</dt><dd>${esc(length(Math.min(...ground)))}</dd><dt>Highest</dt><dd>${esc(length(Math.max(...ground)))}</dd>
        <dt>Climb</dt><dd>${esc(length(gain))}</dd><dt>Descent</dt><dd>${esc(length(loss))}</dd>`;
      this.say(`A profile of ${length(total)}.`);
      this.view.engine.scene.requestRender();
    }
    chart(dist, ground, drawn) {
      const w = 300, h = 140, pad = 44;
      // A flat line is drawn halfway up with an axis of ten metres around it, not on the baseline under its own labels.
      const low = Math.min(...ground, ...drawn), high = Math.max(...ground, ...drawn);
      let lo = low, hi = high;
      if (hi - lo < 10) { const mid = (hi + lo) / 2; lo = mid - 5; hi = mid + 5; }
      const span = hi - lo;
      const x = d => pad + ((w - pad - 6) * d) / (dist[dist.length - 1] || 1);
      const y = v => h - 18 - ((h - 30) * (v - lo)) / span;
      const line = vals => vals.map((v, i) => `${i ? "L" : "M"}${x(dist[i]).toFixed(1)},${y(v).toFixed(1)}`).join("");
      const differs = drawn.some((v, i) => v - ground[i] > 0.5);
      this.$("[data-chart]").innerHTML = `<svg viewBox="0 0 ${w} ${h}" width="100%" role="img" aria-label="Elevation profile: from ${esc(length(low))} to ${esc(length(high))} over ${esc(length(dist[dist.length - 1]))}">
        <path d="${line(ground)} L${x(dist[dist.length - 1])},${h - 18} L${pad},${h - 18} Z" fill="rgba(58,123,213,.18)" stroke="none"/>
        <path d="${line(ground)}" fill="none" stroke="#3a7bd5" stroke-width="2"/>
        ${differs ? `<path d="${line(drawn)}" fill="none" stroke="#d55e00" stroke-width="1.5" stroke-dasharray="4 3"/>` : ""}
        <text x="2" y="${y(hi) + 4}" font-size="10" fill="currentColor">${esc(T("{0} m", num(hi, 0)))}</text>
        <text x="2" y="${y(lo)}" font-size="10" fill="currentColor">${esc(T("{0} m", num(lo, 0)))}</text>
        <text x="${pad}" y="${h - 4}" font-size="10" fill="currentColor">0</text>
        <text x="${w - 6}" y="${h - 4}" font-size="10" fill="currentColor" text-anchor="end">${esc(length(dist[dist.length - 1]))}</text></svg>
        ${differs ? `<p class="hint"><span style="color:#3a7bd5">━</span> Ground &nbsp; <span style="color:#d55e00">┅</span> Buildings and meshes</p>` : ""}`;
    }
  }

  // --------------------------------------------------------------------------------------------- location

  /** A typed point, in any notation coordinates.js reads, as [lon, lat]; null when it is none. */
  function parsePoint(text) {
    const p = root.GraticulaCoordinates.parseCoordinate(text);
    return p && [p[1], p[0]];
  }

  /** The notations a place is written in, and whether the elevation is in feet: the reader's own, kept in the browser. */
  const NOTATIONS = [["dd", "Decimal degrees"], ["ddm", "Degrees and minutes"], ["dms", "Degrees, minutes and seconds"], ["xy", "Longitude, latitude"],
    ["mgrs", "MGRS"], ["utm", "UTM"], ["usng", "USNG"], ["basemap", "Basemap"]];
  const KEPT = "graticula-scene-location";
  const copyIcon = '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true"><path d="M9 9h11v11H9zM5 15H4V4h11v1"/></svg>';
  const tickIcon = '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2.4" aria-hidden="true"><path d="M5 12.5l5 5L19 7"/></svg>';

  /**
   * The place under the pointer, and the one clicked — ADR-375, as ArcGIS's Location tool: its coordinates in the
   * notations the reader chooses, its elevation, its address from the organisation's locators, and the picture of it from
   * a layer of oriented imagery. `options.geocoders()` answers `[{ name, url }]` and `options.ask(url)` a service's JSON;
   * `options.imagery` is scene-oriented.js's reader of pictures. A caller that gives none of them has the coordinates.
   */
  class LocationTool extends Tool {
    constructor(o) {
      super(o, "location");
      const kept = (() => { try { return JSON.parse(localStorage.getItem(KEPT)) || {}; } catch { return {}; } })();
      const known = NOTATIONS.map(([k]) => k);
      this.notations = (Array.isArray(kept.notations) ? kept.notations : ["dd", "dms", "utm", "basemap"]).filter(k => known.includes(k));
      if (!this.notations.length) this.notations = ["dd"];
      this.feet = kept.feet === true;
      this.box.innerHTML = `<h3>Location</h3>
        <p class="hint" data-hint>Point at a place for its coordinates and elevation. Click it to hold it.</p>
        <p class="said sc-said" data-says role="status" aria-live="polite"></p>
        <div data-result class="sc-place"></div>
        <div class="sc-place" data-address hidden></div>
        <div data-imagery hidden></div>
        <div class="row"><button type="button" data-act="new" hidden>New location</button></div>
        <label class="field" for="locGo">Go to a point</label>
        <div class="row"><input type="text" id="locGo" dir="ltr" placeholder="39.93, 32.86" autocomplete="off" style="flex:1"><button type="button" data-act="go">Go</button></div>
        <p class="said bad" id="locGoWhy" role="alert" hidden></p>
        <p class="hint">Latitude then longitude, or a UTM, MGRS or USNG reference. The point is held.</p>
        <details data-settings><summary>Settings</summary>
          <fieldset class="fields"><legend>Coordinates shown</legend>${NOTATIONS.map(([k, label]) => `<label class="check"><input type="checkbox" data-notation="${k}" ${this.notations.includes(k) ? "checked" : ""}> <span>${label}</span></label>`).join("")}</fieldset>
          <label class="field" for="locUnit">Elevation in</label><select id="locUnit"><option value="m">Metres</option><option value="ft"${this.feet ? " selected" : ""}>Feet</option></select>
        </details>`;
      const C = Cs();
      this.handler = new C.ScreenSpaceEventHandler(this.view.engine.scene.canvas);
      this.handler.setInputAction(e => { if (!this.held) this.show(this.view.toMap(e.endPosition)); }, C.ScreenSpaceEventType.MOUSE_MOVE);
      this.clickHandle = this.view.on("click", e => { e.stopPropagation(); const at = this.view.toMap({ x: e.x, y: e.y }); if (at) this.hold(at); });
      this.$("[data-act=go]").addEventListener("click", () => this.go());
      this.$("[data-act=new]").addEventListener("click", () => this.fresh());
      this.$("#locGo").addEventListener("keydown", e => { if (e.key === "Enter") this.go(); });
      this.box.addEventListener("click", e => { const b = e.target.closest("[data-copy]"); if (b) this.copy(b); const more = e.target.closest("[data-act=more]"); if (more) this.others(more); });
      this.$("[data-settings]").addEventListener("change", () => this.set());
      if (o.imagery && o.imagery.layers().length) { this.$("[data-imagery]").hidden = false; o.imagery.start(this.$("[data-imagery]"), text => this.say(text)); }
      this.show(null);
    }
    set() {
      const chosen = [...this.box.querySelectorAll("[data-notation]:checked")].map(b => b.dataset.notation);
      // One is always shown: the last box that was on stays on.
      if (!chosen.length) { this.box.querySelector(`[data-notation="${this.notations[0]}"]`).checked = true; this.notations = [this.notations[0]]; this.say("One notation is always shown."); } else this.notations = chosen;
      this.feet = this.$("#locUnit").value === "ft";
      try { localStorage.setItem(KEPT, JSON.stringify({ notations: this.notations, feet: this.feet })); } catch { /* private mode: for this visit */ }
      this.show(this.at);
    }
    height(z) {
      if (!Number.isFinite(z)) return "—";
      return this.feet ? T("{0} ft", num(z / 0.3048, 1)) : T("{0} m", num(z, 1));
    }
    /** Every notation of a place that is chosen, as `[name, text]`. */
    written(at) {
      const all = root.GraticulaCoordinates.coordinateFormats(at.latitude, at.longitude), [mx, my] = S.mercator(at.longitude, at.latitude);
      // The scene's basemaps are Web Mercator's: metres, east and north.
      all.basemap = Math.abs(at.latitude) < 85.06 ? `${mx.toFixed(1)}, ${my.toFixed(1)}` : "";
      return NOTATIONS.filter(([k]) => this.notations.includes(k)).map(([k, label]) => [label, all[k] || "—"]);
    }
    row(label, text, plain = true) {
      return `<div class="sc-row"><span class="sc-label">${label}</span><span class="sc-value"${plain ? ' translate="no" dir="ltr"' : ""}>${plain === true ? esc(text).split(", ").map(half => `<span class="sc-half">${half}</span>`).join(", ") : esc(text)}</span>${this.held && text !== "—"
        ? `<button type="button" class="tiny" data-copy="${esc(text)}" aria-label="${esc(T("Copy: {0}", T(label)))}" title="${esc(T("Copy: {0}", T(label)))}">${copyIcon}</button>` : ""}</div>`;
    }
    show(at) {
      this.at = at;
      this.$("[data-result]").innerHTML = at ? this.written(at).map(([label, text]) => this.row(label, text)).join("") + this.row("Elevation", this.height(at.z))
        : `<p class="hint">No place is pointed at.</p>`;
    }
    /** Holds a place: marks it, and looks up its address and its picture. */
    async hold(at) {
      this.held = true;
      const turn = this.turn = (this.turn || 0) + 1, C = Cs();
      this.show(at);
      this.source.entities.removeAll();
      this.source.entities.add({ position: at.cartesian || C.Cartesian3.fromDegrees(at.longitude, at.latitude, at.z || 0),
        point: { pixelSize: 12, color: C.Color.fromCssColorString("#d0021b"), outlineColor: C.Color.WHITE, outlineWidth: 2, disableDepthTestDistance: Number.POSITIVE_INFINITY } });
      this.view.engine.scene.requestRender();
      this.$("[data-hint]").textContent = "This place is held. Click another to hold that one instead.";
      this.$("[data-act=new]").hidden = false;
      this.say("The place is held.");
      if (this.options.imagery) this.options.imagery.ask(at);
      await this.address(at, turn);
    }
    /** Follows the pointer again. */
    fresh() {
      this.held = false;
      this.turn = (this.turn || 0) + 1;
      this.source.entities.removeAll();
      this.view.engine.scene.requestRender();
      this.$("[data-address]").hidden = true;
      this.$("[data-hint]").textContent = "Point at a place for its coordinates and elevation. Click it to hold it.";
      if (this.options.imagery) this.options.imagery.clear();
      this.show(null);
      this.say("Following the pointer.");
      const settings = this.$("[data-settings] summary");
      this.$("[data-act=new]").hidden = true;
      if (document.activeElement === document.body) (this.$("#locGo") || settings).focus();
    }
    /** What a locator says is at a place: its address, or null when it says nothing. */
    async named(locator, at) {
      const said = await this.options.ask(`${locator.url}/reverseGeocode?${new URLSearchParams({ f: "json", outSR: "4326", location: JSON.stringify({ x: at.longitude, y: at.latitude, spatialReference: { wkid: 4326 } }) })}`);
      const a = said && said.address;
      return (a && (a.LongLabel || a.Match_addr || a.Address)) || null;
    }
    async address(at, turn) {
      if (!this.options.geocoders) return;
      const box = this.$("[data-address]");
      if (!this.locators) this.locators = await this.options.geocoders().catch(() => []);
      if (turn !== this.turn || !this.locators.length) return;
      box.hidden = false;
      box.innerHTML = this.row("Address or place", T("Finding the address…"), false).replace(/<button[\s\S]*<\/button>/, "");
      let text = null, failed = false;
      try { text = await this.named(this.locators[0], at); } catch (e) { failed = !/unable|no address|not find/i.test(e.message || ""); }
      if (turn !== this.turn) return;
      box.innerHTML = (text ? this.row("Address or place", text, "name").replace(' dir="ltr"', ' dir="auto"')
        : `<div class="sc-row"><span class="sc-label">Address or place</span><span class="sc-value">${failed ? "The locator did not answer." : "No address was found here."}</span></div>`)
        + (this.locators.length > 1 ? `<button type="button" class="linkish" data-act="more">Show more results</button>` : "");
      this.say(text ? T("The place is held: {0}", text) : "The place is held.");
    }
    /** What the organisation's other locators say of the place. */
    async others(button) {
      const at = this.at, turn = this.turn;
      button.disabled = true;
      const found = await Promise.all(this.locators.slice(1).map(async l => ({ l, text: await this.named(l, at).catch(() => null) })));
      if (turn !== this.turn) return;
      const list = document.createElement("div");
      list.tabIndex = -1;
      list.innerHTML = found.map(({ l, text }) => `<div class="sc-row"><span class="sc-label" translate="no">${esc(l.name)}</span><span class="sc-value"${text ? ' translate="no" dir="auto"' : ""}>${text ? esc(text) : "No address was found here."}</span>${text
        ? `<button type="button" class="tiny" data-copy="${esc(text)}" aria-label="${esc(T("Copy: {0}", l.name))}" title="${esc(T("Copy: {0}", l.name))}">${copyIcon}</button>` : ""}</div>`).join("");
      button.replaceWith(list);
      list.focus();
    }
    async copy(button) {
      try { await navigator.clipboard.writeText(button.dataset.copy); this.say(T("Copied: {0}", `\u2068${button.dataset.copy}\u2069`)); button.innerHTML = tickIcon; setTimeout(() => { button.innerHTML = copyIcon; }, 2000); } catch { this.say("The browser did not let this page copy."); }
    }
    async go() {
      const p = root.GraticulaCoordinates.parseCoordinate(this.$("#locGo").value);
      const box = this.$("#locGo"), why = this.$("#locGoWhy");
      why.hidden = !!p;
      why.textContent = p ? "" : "That is not a point this can read: try 39.93, 32.86.";
      if (p) { box.removeAttribute("aria-invalid"); box.removeAttribute("aria-describedby"); } else { box.setAttribute("aria-invalid", "true"); box.setAttribute("aria-describedby", "locGoWhy"); box.focus(); return; }
      const [latitude, longitude] = p, z = await this.view.groundHeight(longitude, latitude);
      // From no higher than now: somebody already near the ground is not taken away from it.
      const above = Number(this.view.camera && this.view.camera.position && this.view.camera.position.z) - (z || 0);
      this.view.goTo({ x: longitude, y: latitude, spatialReference: { wkid: 4326 } }, { height: above > 0 ? Math.min(1500, Math.max(50, above)) : 1500 });
      this.hold({ latitude, longitude, z });
    }
    clear() { super.clear(); if (this.options && this.options.imagery) this.options.imagery.clear(); }
    destroy() { this.handler.destroy(); this.clickHandle.remove(); if (this.options.imagery) this.options.imagery.end(); super.destroy(); }
  }

  // --------------------------------------------------------------------------------------------- search

  /** A search over the scene's own feature layers, by their text fields: no geocoder, which this server does not have. */
  class SearchTool extends Tool {
    constructor(o) {
      super(o, "search");
      this.sources = (o.sources || []).filter(s => s.layer);
      this.box.innerHTML = `<h3>Search</h3>
        <label class="field" for="srText">Search ${this.sources.length === 1 ? esc(this.sources[0].layer.title || "the layer") : "the scene's layers"}</label>
        <div class="row"><input type="search" id="srText" autocomplete="off" style="flex:1" placeholder="${esc((this.sources[0] && this.sources[0].placeholder) || "Name, address, number…")}"><button type="button" class="primary" data-act="go">Search</button></div>
        <p class="said" data-says role="status" aria-live="polite"></p><ul class="sc-results" data-results></ul>`;
      this.$("[data-act=go]").addEventListener("click", () => this.search());
      this.$("#srText").addEventListener("keydown", e => { if (e.key === "Enter") this.search(); });
      this.$("[data-results]").addEventListener("click", e => { const b = e.target.closest("[data-hit]"); if (b) this.open(Number(b.dataset.hit)); });
    }
    async search() {
      const term = this.$("#srText").value.trim();
      if (!term) { this.say("Type what to look for."); return; }
      this.say("Searching…");
      const safe = term.replace(/'/g, "''").toUpperCase();
      this.hits = [];
      for (const src of this.sources) {
        const fields = src.searchFields && src.searchFields.length ? src.searchFields : [src.displayField];
        const where = fields.filter(Boolean).map(f => `UPPER(${f}) LIKE '%${safe}%'`).join(" OR ");
        try {
          const found = await src.layer.queryFeatures({ where, outFields: ["*"], returnGeometry: true, num: 20 });
          for (const f of found.features) this.hits.push({ src, f });
        } catch (e) { console.warn("Search not answered", src.layer.title, e); }
      }
      const list = this.$("[data-results]");
      list.innerHTML = this.hits.map((h, i) => `<li><button type="button" class="linkish" data-hit="${i}"><bdi>${esc((h.src.displayField && h.f.attributes[h.src.displayField]) ?? h.f.getObjectId())}</bdi></button>${this.sources.length > 1 ? ` <span class="hint" translate="no">${esc(h.src.layer.title)}</span>` : ""}</li>`).join("");
      this.say(this.hits.length ? `${this.hits.length} found.` : `Nothing has “${term}” in it.`);
    }
    open(i) {
      const h = this.hits[i];
      if (!h) return;
      const g = h.f.geometry;
      if (g && g.x !== undefined) this.view.goTo({ x: g.x, y: g.y, spatialReference: { wkid: 4326 } }, { height: 600 });
      else if (g) {
        const coords = (g.rings || g.paths || []).flat();
        if (coords.length) {
          const xs = coords.map(c => c[0]), ys = coords.map(c => c[1]);
          const box = S.extent({ xmin: Math.min(...xs), ymin: Math.min(...ys), xmax: Math.max(...xs), ymax: Math.max(...ys), spatialReference: { wkid: 4326 } });
          this.view.goTo({ target: box.expand(3), tilt: 45 });
        }
      }
      this.view.openPopup({ features: [h.f] });
    }
  }

  // --------------------------------------------------------------------------------------------- building explorer

  /** A building scene layer's levels, phases and disciplines — Scene Viewer's building explorer. */
  class BuildingTool extends Tool {
    constructor(o) {
      super(o, "building");
      this.layers = o.layers || [];
      this.box.innerHTML = `<h3>Building explorer</h3>
        ${this.layers.length > 1 ? `<label class="field" for="bxLayer">Building</label><select id="bxLayer">${this.layers.map((l, i) => `<option value="${i}" translate="no">${esc(l.title)}</option>`).join("")}</select>` : ""}
        <label class="field" for="bxLevel">Level</label><select id="bxLevel"><option value="">All levels</option></select>
        <label class="field" for="bxPhase">Construction phase</label><select id="bxPhase"><option value="">All phases</option></select>
        <fieldset class="fields" data-disc><legend>Disciplines</legend></fieldset>
        <p class="said" data-says role="status" aria-live="polite"></p>`;
      this.box.addEventListener("change", e => {
        if (e.target.id === "bxLayer") this.read();
        else if (e.target.id === "bxLevel" || e.target.id === "bxPhase") this.filter();
        else if (e.target.dataset.sub !== undefined) this.toggle(e.target);
      });
      this.read();
    }
    provider() {
      const layer = this.layers[Number((this.$("#bxLayer") || {}).value || 0)];
      const v = layer && this.view._views.get(layer);
      return v && v.i3s;
    }
    async read() {
      const layer = this.layers[Number((this.$("#bxLayer") || {}).value || 0)];
      if (!layer) {
        for (const el of this.box.querySelectorAll("select")) el.disabled = true;
        this.say("This scene has no building scene layer. Add one to explore its levels, phases and disciplines.");
        return;
      }
      let p = this.provider();
      if (!p) {
        // Drawn a moment after the tool opens when the scene has just been opened: wait for it rather than give up.
        this.say("The building is still loading.");
        try { await this.view.whenLayerView(layer); } catch { this.say("The building could not be drawn."); return; }
        p = this.provider();
        if (!p) { this.say("The building could not be drawn."); return; }
        this.say("");
      }
      const values = async name => { try { return (await p.getAttributeValues(name)) || []; } catch { return []; } };
      const [levels, phases] = await Promise.all([values("BldgLevel"), values("CreatedPhase")]);
      this.$("#bxLevel").innerHTML = `<option value="">All levels</option>${[...levels].sort((a, b) => Number(a) - Number(b)).map(v => `<option value="${esc(v)}">Level ${esc(v)}</option>`).join("")}`;
      this.$("#bxPhase").innerHTML = `<option value="">All phases</option>${[...phases].sort((a, b) => Number(a) - Number(b)).map(v => `<option value="${esc(v)}">Phase ${esc(v)}</option>`).join("")}`;
      const subs = p.sublayers || [];
      this.subs = subs;
      this.$("[data-disc]").innerHTML = `<legend>Disciplines</legend>${subs.length ? subs.map((s, i) => `<label class="check"><input type="checkbox" data-sub="${i}" ${s.show !== false ? "checked" : ""}> ${esc(s.name)}</label>`).join("") : `<span class="hint">This building has no disciplines to choose from.</span>`}`;
      this.say("");
    }
    async filter() {
      const p = this.provider();
      if (!p) return;
      const filters = [];
      const level = this.$("#bxLevel").value, phase = this.$("#bxPhase").value;
      if (level) filters.push({ name: "BldgLevel", values: [level] });
      if (phase) filters.push({ name: "CreatedPhase", values: [...this.$("#bxPhase").options].map(o => o.value).filter(v => v !== "" && Number(v) <= Number(phase)) });
      try { await p.filterByAttributes(filters); this.say(filters.length ? "Filtered." : "Every level and phase is shown."); } catch (e) { this.say(`Not filtered: ${e.message}`); }
      this.view.engine.scene.requestRender();
    }
    toggle(box) {
      const s = this.subs && this.subs[Number(box.dataset.sub)];
      if (s) s.show = box.checked;
      this.view.engine.scene.requestRender();
    }
    clear() { super.clear(); const p = this.provider(); if (p) { try { p.filterByAttributes([]); } catch { /* nothing filtered */ } for (const s of p.sublayers || []) s.show = true; } }
  }

  // --------------------------------------------------------------------------------------------- time

  /** A window of time over the scene's time-aware layers, moved by hand or played. */
  class TimeTool extends Tool {
    constructor(o) {
      super(o, "time");
      const full = o.fullTimeExtent;
      this.start = +full.start; this.end = +full.end;
      const steps = 100;
      this.box.innerHTML = `<h3>Time</h3>
        <p class="hint">Only what falls in the window is shown. Move either end, or play the window through the whole time.</p>
        <label class="field" for="tmFrom">From <span data-from></span></label><input type="range" id="tmFrom" min="0" max="${steps}" value="0">
        <label class="field" for="tmTo">To <span data-to></span></label><input type="range" id="tmTo" min="0" max="${steps}" value="${steps}">
        <div class="row"><button type="button" data-act="play">Play</button></div>
        <p class="said" data-says role="status" aria-live="polite"></p>`;
      this.layers = () => this.view.map.allLayers.filter(l => l.timeInfo && l.timeInfo.fullTimeExtent);
      this.$("#tmFrom").addEventListener("input", () => this.apply("from"));
      this.$("#tmTo").addEventListener("input", () => this.apply("to"));
      this.$("[data-act=play]").addEventListener("click", () => this.play());
      this.apply();
    }
    at(v) { return new Date(this.start + ((this.end - this.start) * Number(v)) / 100); }
    apply(moved) {
      const from = this.$("#tmFrom"), to = this.$("#tmTo");
      if (Number(from.value) > Number(to.value)) { if (moved === "from") to.value = from.value; else from.value = to.value; }
      const a = this.at(from.value), b = this.at(to.value);
      this.$("[data-from]").textContent = a.toLocaleString();
      this.$("[data-to]").textContent = b.toLocaleString();
      clearTimeout(this._soon);
      // The layers are asked again once the slider rests, not at every step of it.
      this._soon = setTimeout(() => { for (const l of this.layers()) l.timeExtent = { start: a, end: b }; }, 250);
    }
    play() {
      const button = this.$("[data-act=play]");
      if (this._timer) { clearInterval(this._timer); this._timer = null; button.textContent = "Play"; this.say("Stopped."); return; }
      const from = this.$("#tmFrom"), to = this.$("#tmTo");
      const width = Math.max(5, Number(to.value) - Number(from.value));
      from.value = "0"; to.value = String(width);
      button.textContent = "Stop";
      this._timer = setInterval(() => {
        if (Number(to.value) >= 100) { this.play(); return; }
        from.value = String(Number(from.value) + 5); to.value = String(Math.min(100, Number(to.value) + 5));
        this.apply();
      }, 1500);
      this.say("Playing.");
    }
    clear() {
      super.clear();
      if (this._timer) { clearInterval(this._timer); this._timer = null; }
      clearTimeout(this._soon);
      if (this.layers) for (const l of this.layers()) l.timeExtent = null;
    }
  }

  // --------------------------------------------------------------------------------------------- editing

  /** A geometry in degrees (and metres up, for a layer with heights), as applyEdits takes one: ArcGIS JSON, WGS 84. */
  function geometryOf(positions, kind, hasZ) {
    const pt = p => { const c = carto(p); const out = [deg(c.longitude), deg(c.latitude)]; if (hasZ) out.push(c.height); return out; };
    const sr = { wkid: 4326 };
    if (kind === "point") { const [x, y, z] = pt(positions[0]); return hasZ ? { x, y, z, spatialReference: sr } : { x, y, spatialReference: sr }; }
    const coords = positions.map(pt);
    if (kind === "polyline") return { paths: [coords], spatialReference: sr, ...(hasZ ? { hasZ: true } : {}) };
    return { rings: [[...coords, coords[0]]], spatialReference: sr, ...(hasZ ? { hasZ: true } : {}) };
  }

  /**
   * Scene Viewer's Edit: add a feature to a layer the reader may edit, placed in 3D (at its height where the layer keeps
   * heights), or pick one in the scene to change its attributes or delete it. The server decides who may edit; what is
   * offered here is what the layer's capabilities say. A 3D object layer's models are not edited here (ADR-366).
   */
  class EditorTool extends Tool {
    constructor(o) {
      super(o, "edit");
      this.infos = (o.layerInfos || []).filter(i => i.enabled && i.layer && i.layer.type === "feature");
      this.box.innerHTML = `<h3>Edit</h3>
        ${this.infos.length ? `<label class="field" for="edLayer">Layer</label>
        <select id="edLayer">${this.infos.map((i, k) => `<option value="${k}" translate="no">${esc(i.layer.title)}</option>`).join("")}</select>
        <div class="row" style="margin-top:8px"><button type="button" class="primary" data-act="add">Add a feature</button><button type="button" data-act="pick">Select a feature</button></div>`
        : `<p class="hint">No layer of this scene takes edits from you.</p>`}
        ${(o.layerInfos || []).some(i => i.layer && i.layer.type !== "feature") ? `<p class="hint">A 3D object layer's models are edited in ArcGIS Pro or by uploading a new model in Studio; here its features are edited through the layer it was made from.</p>` : ""}
        <p class="said" data-says role="status" aria-live="polite"></p><form data-form hidden></form>`;
      if (!this.infos.length) return;
      this.$("[data-act=add]").addEventListener("click", () => this.add());
      this.$("[data-act=pick]").addEventListener("click", () => this.pick());
      this.$("[data-form]").addEventListener("submit", e => { e.preventDefault(); this.save(); });
      this.$("[data-form]").addEventListener("click", e => {
        if (e.target.dataset.act === "delete") this.remove();
        if (e.target.dataset.act === "cancel") this.closeForm();
      });
    }
    layer() { return this.infos[Number(this.$("#edLayer").value)].layer; }
    async add() {
      const layer = this.layer();
      const kind = layer.geometryType === "point" ? "point" : layer.geometryType === "polyline" ? "polyline" : "polygon";
      this.closeForm();
      this.say(kind === "point" ? "Click where the feature goes." : "Click its points, or type them; then press Finish.");
      let pts;
      try {
        pts = await sketch(this.view, { kind: kind === "point" ? "point" : kind === "polyline" ? "line" : "area", max: kind === "point" ? 1 : Infinity, signal: this.placing(), source: this.source, ...this.placeAt() });
      } catch { this.say("Cancelled."); return; }
      this.editing = { layer, adding: true, geometry: geometryOf(pts, kind, !!layer.hasZ), attributes: {} };
      this.openForm();
    }
    async pick() {
      this.closeForm();
      this.say("Click a feature of the layer.");
      let p;
      const signal = this.placing();
      const layer = this.layer();
      try {
        const hit = await new Promise((resolve, reject) => {
          const C = Cs();
          const handler = new C.ScreenSpaceEventHandler(this.view.engine.scene.canvas);
          this.view._picking = true;
          const done = v => { handler.destroy(); this.view._picking = false; signal.removeEventListener("abort", stop); resolve(v); };
          const stop = () => { handler.destroy(); this.view._picking = false; reject(abortError()); };
          signal.addEventListener("abort", stop);
          handler.setInputAction(async e => {
            const found = await this.view.hitTest(e.position);
            const mine = found.results.find(r => r.layer === layer);
            if (mine) done(mine); else this.say("That is not a feature of this layer. Click one, or press Escape.");
          }, C.ScreenSpaceEventType.LEFT_CLICK);
        });
        p = hit;
      } catch { this.say("Cancelled."); return; }
      this.editing = { layer, adding: false, attributes: { ...p.attributes } };
      this.openForm();
    }
    fields(layer) {
      return (layer.fields || []).filter(f => !["oid", "global-id", "geometry", "blob", "raster", "xml"].includes(f.type) && f.editable !== false
        && !/^(shape_(length|area)|created_|last_edited_)/i.test(f.name));
    }
    openForm() {
      const { layer, adding, attributes } = this.editing;
      const form = this.$("[data-form]");
      const input = f => {
        const v = attributes[f.name];
        const id = `ed-${esc(f.name)}`;
        if (f.domain && f.domain.type === "codedValue") {
          return `<select id="${id}" data-field="${esc(f.name)}"><option value=""></option>${f.domain.codedValues.map(c => `<option value="${esc(c.code)}" ${String(c.code) === String(v) ? "selected" : ""} translate="no">${esc(c.name)}</option>`).join("")}</select>`;
        }
        const type = ["small-integer", "integer", "long", "big-integer", "single", "double"].includes(f.type) ? "number" : f.type === "date" ? "date" : "text";
        const shown = type === "date" && v ? new Date(v).toISOString().slice(0, 10) : v ?? "";
        return `<input id="${id}" type="${type}" data-field="${esc(f.name)}" value="${esc(shown)}" ${type === "number" ? 'step="any"' : ""} ${f.length ? `maxlength="${f.length}"` : ""}>`;
      };
      form.innerHTML = `${this.fields(layer).map(f => `<label class="field" for="ed-${esc(f.name)}" translate="no">${esc(f.alias || f.name)}</label>${input(f)}`).join("")}
        <div class="row" style="margin-top:10px"><button type="submit" class="primary">${adding ? "Add" : "Save"}</button>
        ${adding ? "" : `<button type="button" class="danger" data-act="delete">Delete</button>`}<button type="button" data-act="cancel">Cancel</button></div>`;
      form.hidden = false;
      this.say(adding ? "Fill in its attributes and add it." : "Change its attributes, or delete it.");
      form.querySelector("input, select, button")?.focus();
    }
    closeForm() { const f = this.$("[data-form]"); if (f) { f.hidden = true; f.innerHTML = ""; } this.editing = null; this.source.entities.removeAll(); }
    read(layer) {
      const out = {};
      for (const el of this.$("[data-form]").querySelectorAll("[data-field]")) {
        const f = layer.fields.find(x => x.name === el.dataset.field);
        const v = el.value;
        out[el.dataset.field] = v === "" ? null : el.type === "number" ? Number(v) : el.type === "date" ? Date.parse(v) : v;
        if (f && f.domain && f.domain.type === "codedValue" && v !== "" && ["small-integer", "integer", "long"].includes(f.type)) out[el.dataset.field] = Number(v);
      }
      return out;
    }
    applyEdits(layer, body) {
      return layer.applyEdits({ addFeatures: body.adds, updateFeatures: body.updates, deleteFeatures: body.deletes });
    }
    async save() {
      const { layer, adding, geometry, attributes } = this.editing;
      const values = this.read(layer);
      try {
        if (adding) await this.applyEdits(layer, { adds: [{ geometry, attributes: values }] });
        else await this.applyEdits(layer, { updates: [{ attributes: { ...values, [layer.objectIdField]: attributes[layer.objectIdField] } }] });
        await this.view._redraw(layer);
        this.closeForm();
        this.say(adding ? "The feature was added." : "The feature was saved.");
      } catch (e) { this.say(`Not saved: ${e.message}`); }
    }
    async remove() {
      const { layer, attributes } = this.editing;
      try {
        await this.applyEdits(layer, { deletes: [attributes[layer.objectIdField]] });
        await this.view._redraw(layer);
        this.view.closePopup();
        this.closeForm();
        this.say("The feature was deleted.");
      } catch (e) { this.say(`Not deleted: ${e.message}`); }
    }
  }

  // --------------------------------------------------------------------------------------------- volume, viewshed, dimensions

  /** The life an analysis has in the view: drawn in a source of its own, cleared, and taken away. */
  class Analysis extends S.Watchable {
    constructor(o = {}, name) {
      super();
      this.view = o.view || null;
      this.name = name;
      this.type = name;
      this.result = null;
      this.error = null;
      this.source = null;
    }
    attach(view) {
      this.view = view;
      if (!this.source) this.source = ownSource(view, this.name);
    }
    detach(view) {
      if (this.source && view.engine) view.engine.dataSources.remove(this.source, true);
      this.source = null;
    }
    set(name, value) { const old = this[name]; this[name] = value; this._notify(name, value, old); }
    ensure() { if (!this.source) this.attach(this.view); return this.source; }
    destroy() { if (this.view) this.detach(this.view); }
  }

  /**
   * Cut and fill under an area: the ground (and what stands on it) against a flat surface at the average height of the
   * area's corners, summed over a grid of up to 2,500 cells. `result` is `{ cutVolume, fillVolume, netVolume }`, each
   * `{ value, unit: "cubic-meters" }`.
   */
  class VolumeAnalysis extends Analysis {
    constructor(o) { super(o, "volume"); this.geometry = null; }
    get count() { return this.geometry ? 1 : 0; }
    async place({ signal, controls = null, say = null } = {}) {
      const C = Cs();
      const ds = this.ensure();
      ds.entities.removeAll();
      const pts = await sketch(this.view, { kind: "area", signal, source: ds, controls, say });
      if (pts.length < 3) throw new Error("an area needs three corners");
      this.geometry = pts;
      const { frame, points } = local(pts);
      const xs = points.map(p => p[0]), ys = points.map(p => p[1]);
      const minX = Math.min(...xs), maxX = Math.max(...xs), minY = Math.min(...ys), maxY = Math.max(...ys);
      const step = Math.max(0.5, Math.sqrt(((maxX - minX) * (maxY - minY)) / 2500));
      const cells = [];
      for (let x = minX + step / 2; x < maxX; x += step) for (let y = minY + step / 2; y < maxY; y += step) if (inside(x, y, points)) cells.push([x, y]);
      const lonLats = cells.map(([x, y]) => { const c = carto(C.Matrix4.multiplyByPoint(frame, new C.Cartesian3(x, y, 0), new C.Cartesian3())); return [deg(c.longitude), deg(c.latitude)]; });
      try {
        // The corners are sampled with the cells, in one call: a corner's clicked height is where the click met the
        // drawn tile, which is not the height the samples read, and on flat ground every cell was cut (ux round 92, 1).
        const corners = pts.map(p => { const c = carto(p); return [deg(c.longitude), deg(c.latitude)]; });
        const all = await heightsAt(this.view, [...corners, ...lonLats]);
        const ref = all.slice(0, corners.length).reduce((a, b) => a + b, 0) / corners.length;
        const heights = all.slice(corners.length);
        let cut = 0, fill = 0;
        const cellArea = step * step;
        for (const h of heights) { if (h > ref) cut += (h - ref) * cellArea; else fill += (ref - h) * cellArea; }
        const blue = C.Color.fromCssColorString("#3a7bd5");
        const plane = pts.map(p => { const c = carto(p); return C.Cartesian3.fromRadians(c.longitude, c.latitude, ref); });
        ds.entities.add({ polygon: { hierarchy: new C.PolygonHierarchy(plane), perPositionHeight: true, material: blue.withAlpha(0.3) } });
        ds.entities.add({ polyline: { positions: [...plane, plane[0]], width: 2, material: blue } });
        this.set("error", null);
        this.set("result", { cutVolume: { value: cut, unit: "cubic-meters" }, fillVolume: { value: fill, unit: "cubic-meters" }, netVolume: { value: cut - fill, unit: "cubic-meters" } });
      } catch (e) {
        this.set("error", e);
      }
      this.view.engine.scene.requestRender();
    }
    clear() { this.geometry = null; if (this.source) this.source.entities.removeAll(); this.set("result", null); this.view && this.view.engine.scene.requestRender(); }
  }

  /**
   * What an observer sees: from where they stand (eyes 1.6 m up) towards where they look, across 90°, out to the point
   * clicked. Rays every 1.25° are walked out in 80 steps over the ground and what stands on it; a step is seen when no
   * step before it rises higher in the observer's view. Seen is green, hidden red, as Scene Viewer colours them.
   */
  class ViewshedAnalysis extends Analysis {
    constructor(o) { super(o, "viewshed"); this.viewsheds = []; }
    get count() { return this.viewsheds.length; }
    async place({ signal, controls = null, say = null } = {}) {
      const ds = this.ensure();
      while (!(signal && signal.aborted)) {
        let pts;
        try { pts = await sketch(this.view, { kind: "line", max: 2, signal, source: ds, controls, say }); } catch (e) { if (this.viewsheds.length) return; throw e; }
        await this.compute(pts[0], pts[1]);
      }
    }
    async compute(at, towards) {
      const C = Cs();
      const ds = this.ensure();
      const eye = 1.6, fov = 90, rays = 72, steps = 80;
      const o = carto(at);
      const range = Math.max(30, groundDistance(at, towards));
      const geo = new C.EllipsoidGeodesic(o, carto(towards));
      const heading = C.Math.toDegrees(geo.startHeading);
      const eyeH = o.height + eye;
      const lonLats = [], index = [];
      for (let r = 0; r <= rays; r++) {
        const az = heading - fov / 2 + (fov * r) / rays;
        const end = destination(o, az, range);
        const g = new C.EllipsoidGeodesic(o, end);
        for (let s = 1; s <= steps; s++) {
          const c = g.interpolateUsingFraction(s / steps);
          lonLats.push([deg(c.longitude), deg(c.latitude)]);
          index.push([r, s]);
        }
      }
      const heights = await heightsAt(this.view, lonLats);
      const green = C.Color.fromCssColorString("#009e73").withAlpha(0.6), red = C.Color.fromCssColorString("#d55e00").withAlpha(0.6);
      const made = [];
      for (let r = 0; r <= rays; r++) {
        let best = -Infinity, run = [], state = null;
        const flush = () => { if (run.length > 1) made.push(ds.entities.add({ polyline: { positions: run, width: 4, material: state ? green : red, clampToGround: true } })); };
        for (let s = 1; s <= steps; s++) {
          const k = r * steps + (s - 1);
          const d = (range * s) / steps;
          const angle = Math.atan2(heights[k] - eyeH, d);
          const seen = angle >= best - 1e-6;
          if (angle > best) best = angle;
          const p = C.Cartesian3.fromDegrees(lonLats[k][0], lonLats[k][1]);
          if (state === null) state = seen;
          if (seen !== state) { run.push(p); flush(); run = [p]; state = seen; } else run.push(p);
        }
        flush();
      }
      made.push(ds.entities.add({ position: C.Cartesian3.fromRadians(o.longitude, o.latitude, eyeH), point: { pixelSize: 9, color: C.Color.fromCssColorString("#0072b2"), outlineColor: C.Color.WHITE, outlineWidth: 2, disableDepthTestDistance: Number.POSITIVE_INFINITY } }));
      this.viewsheds.push({ observer: { x: deg(o.longitude), y: deg(o.latitude), z: eyeH }, heading, range, entities: made });
      this.view.engine.scene.requestRender();
    }
    clear() { this.viewsheds = []; if (this.source) this.source.entities.removeAll(); this.view && this.view.engine.scene.requestRender(); }
  }
  /** The point a distance away along a heading on the ellipsoid. */
  function destination(from, headingDeg, distance) {
    const C = Cs();
    const R = 6371008.8, d = distance / R, h = C.Math.toRadians(headingDeg);
    const lat = Math.asin(Math.sin(from.latitude) * Math.cos(d) + Math.cos(from.latitude) * Math.sin(d) * Math.cos(h));
    const lon = from.longitude + Math.atan2(Math.sin(h) * Math.sin(d) * Math.cos(from.latitude), Math.cos(d) - Math.sin(from.latitude) * Math.sin(lat));
    return new C.Cartographic(lon, lat, 0);
  }

  /** Lengths put on the scene between two clicked points, as many as the reader places. */
  class DimensionAnalysis extends Analysis {
    constructor(o) { super(o, "dimension"); this.dimensions = []; }
    get count() { return this.dimensions.length; }
    async place({ signal, controls = null, say = null } = {}) {
      const C = Cs();
      const ds = this.ensure();
      while (!(signal && signal.aborted)) {
        let pts;
        try { pts = await sketch(this.view, { kind: "line", max: 2, signal, source: ds, controls, say }); } catch (e) { if (this.dimensions.length) return; throw e; }
        this._measure(pts[0], pts[1]);
      }
    }
    /**
     * A dimension between two points given rather than clicked, as the SDK's `dimensions.add(new LengthDimension(…))`:
     * `{ startPoint, endPoint }`, each `{ longitude, latitude, z }` or `{ x, y, z }` in degrees and metres.
     */
    add({ startPoint, endPoint }) {
      const C = Cs();
      const at = p => C.Cartesian3.fromDegrees(p.longitude ?? p.x, p.latitude ?? p.y, p.z || 0);
      this.ensure();
      return this._measure(at(startPoint), at(endPoint));
    }
    _measure(a, b) {
      const C = Cs();
      const ds = this.ensure();
      const d = C.Cartesian3.distance(a, b);
      const white = C.Color.WHITE;
      const made = [
        ds.entities.add({ polyline: { positions: [a, b], width: 2, material: white, depthFailMaterial: new C.PolylineDashMaterialProperty({ color: white }) } }),
        ds.entities.add({ position: a, point: { pixelSize: 6, color: white, disableDepthTestDistance: Number.POSITIVE_INFINITY } }),
        ds.entities.add({ position: b, point: { pixelSize: 6, color: white, disableDepthTestDistance: Number.POSITIVE_INFINITY } }),
        ds.entities.add(label(C, length(d), C.Cartesian3.midpoint(a, b, new C.Cartesian3()))),
      ];
      const dimension = { length: d, entities: made };
      this.dimensions.push(dimension);
      this.view.engine.scene.requestRender();
      return dimension;
    }
    clear() { this.dimensions = []; if (this.source) this.source.entities.removeAll(); this.view && this.view.engine.scene.requestRender(); }
  }

  /** An analysis a slide kept, made again: a slice. Other kinds are not kept by a slide (ADR-270 §5.19). */
  function analysisFromJSON(json) {
    if (json && json.type === "slice") return new SliceAnalysis(json);
    return null;
  }

  Object.assign(S.tools, {
    distance: DistanceTool, area: AreaTool, sight: LineOfSightTool, slice: SliceTool,
    shadow: class extends DaylightTool { constructor(o) { super(o, { shadows: true }); } },
    daylight: DaylightTool, weather: WeatherTool, profile: ProfileTool, location: LocationTool, search: SearchTool,
    building: BuildingTool, time: TimeTool, edit: EditorTool,
  });
  Object.assign(S.analyses, { volume: VolumeAnalysis, viewshed: ViewshedAnalysis, dimension: DimensionAnalysis, slice: SliceAnalysis });
  S.analysisFromJSON = analysisFromJSON;
  S.sketch = sketch;
  S.parsePoint = parsePoint;
})(typeof window !== "undefined" ? window : globalThis);
