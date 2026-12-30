/*
  Pictures of a place in a scene — ADR-375: the oriented imagery part of Scene Viewer's Location tool. A place held in the
  scene is looked up in a layer of oriented imagery; the best picture of it opens in the tool's panel, and the scene shows
  where the camera stood, the pyramid it saw through and the ground in the picture. "Look from the camera" moves the
  scene to where the camera stood and lays the picture over the scene there, so the two can be compared.

  oriented-core.js finds the picture, oriented-source.js reads it and oriented-viewer.js shows it, as in Map Viewer; this
  file draws in the scene. Nothing of it is saved.
*/
(function (root) {
  "use strict";

  const O = root.GraticulaOriented, S = root.Graticula && root.Graticula.scene;
  if (!O || !S || !root.GraticulaOrientedViewer) return;
  const RAD = Math.PI / 180, HALF = 6378137;
  const t = (key, ...values) => (root.GraticulaI18n ? root.GraticulaI18n.t(key, ...values) : String(key).replace(/\{(\d+)\}/g, (_, i) => String(values[Number(i)] ?? "")));
  const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const degrees = (x, y) => [x / HALF / RAD, Math.atan(Math.sinh(y / HALF)) / RAD];

  class SceneImagery {
    constructor({ view, layers, json, token, wide }) {
      Object.assign(this, { view, layers, wide });
      this.reader = root.GraticulaOrientedSource.reader({ t, json, token });
      this.turn = 0;
      this.grounds = new Map();
      this.heights = new Map();
      this.known = new Map();
    }

    /** Draws the part of the panel, under the place's address. */
    start(box, say) {
      const C = S.engine();
      this.box = box;
      this.say = say;
      this.marks = new C.CustomDataSource("oriented imagery");
      this.view.engine.dataSources.add(this.marks);
      const all = this.layers();
      this.layer = all[all.length - 1];
      box.innerHTML = `<h4>Oriented imagery</h4>
        ${all.length > 1 ? `<label class="field" for="scoiLayer">Images from</label><select id="scoiLayer">${all.map((l, i) => `<option translate="no" value="${i}"${l === this.layer ? " selected" : ""}>${esc(l.title)}</option>`).join("")}</select>` : `<p class="hint">${esc(t("Images from: {0}", `\u2068${this.layer.title}\u2069`))}</p>`}
        <p class="hint" data-scoi="says" role="status" tabindex="-1">Click a place to see the best picture of it.</p>
        <div data-scoi="picture" class="scoi-picture" hidden></div>
        <div data-scoi="look" hidden><div class="row"><button type="button" data-scoi="from">Look from the camera</button></div>
          <div data-scoi="over" hidden><label class="field" for="scoiShare">Picture over the scene <span data-scoi="share" aria-hidden="true">70%</span></label><input type="range" id="scoiShare" min="0" max="100" step="5" value="70" aria-label="Picture over the scene" aria-valuetext="70%">
            <div class="sc-ends" aria-hidden="true"><span>Scene</span><span>Picture</span></div></div></div>`;
      box.querySelector("#scoiLayer")?.addEventListener("change", e => { this.layer = all[Number(e.target.value)]; const at = this.at; this.clear(); if (at) this.ask(at); });
      box.addEventListener("click", e => { if (e.target.closest("[data-scoi=from]")) this.from(); });
      box.querySelector("#scoiShare").addEventListener("input", e => { e.target.setAttribute("aria-valuetext", `${e.target.value}%`); this.part("share").textContent = `${e.target.value}%`; if (this.sheet) { this.sheet.appearance.material.uniforms.color = C.Color.WHITE.withAlpha(Number(e.target.value) / 100); this.view.engine.scene.requestRender(); } });
    }

    part(name) { return this.box.querySelector(`[data-scoi="${name}"]`); }
    tell(text, bad = false) { const p = this.part("says"); p.textContent = text; p.classList.toggle("bad", bad); p.hidden = !text; }

    /** The layer as oriented-source.js reads one. */
    of() { return { url: this.layer.queryUrl || this.layer.url, info: this.layer.serviceDocument || {}, properties: this.layer.orientedImagery || {} }; }

    /** Looks up a place, in degrees, and opens the best picture of it. */
    async ask(at) {
      if (!this.box || !this.layer) return;
      const turn = ++this.turn, place = S.mercator(at.longitude, at.latitude);
      this.at = at;
      this.tell(t("Looking for pictures…"));
      let read;
      try {
        read = this.known.get(this.layer);
        if (!read || !read.whole) { read = await this.reader.cameras(this.of(), { where: this.layer.definitionExpression || "1=1", place }); this.known.set(this.layer, read); }
      } catch (e) { if (turn === this.turn) this.tell(t("The pictures could not be read: {0}", t(e.message || String(e))), true); return; }
      if (turn !== this.turn) return;
      const found = O.showing(read.cameras, place[0], place[1], this.of().properties);
      if (!found.length) { this.shut(); this.tell(t("No picture of this layer shows that place."), true); return; }
      this.tell(found.length === 1 ? t("1 picture shows this place.") : t("{0} pictures show this place.", found.length));
      const v = this.viewer || this.open();
      v.set(read.cameras, this.of().properties);
      v.ask(place);
      await v.open(v.found[0].cam);
    }

    open() {
      const box = this.part("picture");
      box.hidden = false;
      this.viewer = root.GraticulaOrientedViewer.create(box, {
        t,
        picture: (cam, what, progress) => this.reader.picture(this.of(), cam, what, what === "video" ? progress : null),
        small: cam => this.reader.picture(this.of(), cam, "image", null, true),
        heights: async cam => { if (!this.heights.has(cam.id)) this.heights.set(cam.id, await this.reader.heights(this.of(), cam)); return this.heights.get(cam.id); },
        depth: cam => this.reader.depth(this.of(), cam),
        opened: () => { this.unlay(); this.part("look").hidden = true; this.draw(); },
        filmed: () => this.draw(),
        moved: () => {
          const v = this.viewer;
          if (v && v.one.ready && v.cam) this.part("look").hidden = !!(v.cam.pano || v.cam.unknown || O.isVideo(v.cam.type));
          if (!this.frame) this.frame = requestAnimationFrame(() => { this.frame = 0; if (this.viewer) { this.draw(); this.viewer.drawWays(); } });
        },
        measured: (places, shape) => { this.measured = { places, shape }; this.draw(); },
        wide: on => this.wide(on),
        close: () => { this.shut(); this.tell(t("The picture is closed. Click a place to see the best picture of it.")); (this.box.querySelector("#scoiLayer") || this.part("says")).focus(); },
      });
      return this.viewer;
    }

    /** The ground's height under a camera in the scene, asked for once. */
    async ground(cam) {
      if (!this.grounds.has(cam.id)) this.grounds.set(cam.id, await this.view.groundHeight(...degrees(cam.x, cam.y)));
      return this.grounds.get(cam.id);
    }

    /** A place in a camera's frame — east, north and up from the ground under it, in metres — in the scene. */
    world(cam, p, ground) {
      const [lon, lat] = degrees(...O.toMap(cam, p));
      return S.engine().Cartesian3.fromDegrees(lon, lat, ground + p[2]);
    }

    /** The four corners of a frame's picture, as far from the camera as it is said to see. */
    corners(cam, ground) {
      const far = Math.max(2, Math.min(cam.far || 50, 500));
      return [[0, 0], [cam.w, 0], [cam.w, cam.h], [0, cam.h]].map(([x, y]) => this.world(cam, O.toDepth(cam, x, y, far), ground));
    }

    /** Draws where the camera stands, what it sees through and the ground in the picture. */
    async draw() {
      const v = this.viewer, cam = v && v.cam;
      if (!cam || !this.marks) { if (this.marks) this.marks.entities.removeAll(); this.view.engine.scene.requestRender(); return; }
      const C = S.engine(), ground = await this.ground(cam);
      if (this.viewer !== v || v.cam !== cam) return;
      const red = C.Color.fromCssColorString("#d0021b"), all = [], line = (positions, more = {}) => all.push({ polyline: { positions, width: 2, material: red, depthFailMaterial: red.withAlpha(0.35), ...more } });
      const eye = this.world(cam, [0, 0, cam.height], ground);
      all.push({ position: eye, point: { pixelSize: 12, color: red, outlineColor: C.Color.WHITE, outlineWidth: 2, disableDepthTestDistance: Number.POSITIVE_INFINITY } });
      if (cam.height > 0.5) line([this.world(cam, [0, 0, 0], ground), eye]);
      if (!cam.pano && !cam.unknown && cam.w && cam.v !== undefined && !this.sheet) {
        const c = this.corners(cam, ground);
        for (const p of c) line([eye, p]);
        line([...c, c[0]]);
      }
      const ring = v.outline();
      if (ring && !this.sheet) all.push({ polygon: { hierarchy: ring.map(p => C.Cartesian3.fromDegrees(...degrees(p[0], p[1]))), material: red.withAlpha(0.18), classificationType: C.ClassificationType.TERRAIN } });
      const m = this.measured;
      if (m && m.places && m.places.length) {
        const amber = C.Color.fromCssColorString("#ffb300"), at = m.places.map(p => C.Cartesian3.fromDegrees(...degrees(p[0], p[1])));
        if (at.length === 1) all.push({ position: at[0], point: { pixelSize: 10, color: amber, outlineColor: C.Color.BLACK, outlineWidth: 2, heightReference: C.HeightReference.CLAMP_TO_GROUND, disableDepthTestDistance: Number.POSITIVE_INFINITY } });
        else all.push({ polyline: { positions: m.shape === "area" ? [...at, at[0]] : at, width: 4, material: amber, clampToGround: true } });
      }
      const e = this.marks.entities;
      e.suspendEvents();
      e.removeAll();
      for (const one of all) e.add(one);
      e.resumeEvents();
      this.view.engine.scene.requestRender();
    }

    /** Looks from where the camera stood, with its picture laid over the scene; pressed again, looks from where it was. */
    async from() {
      const v = this.viewer, button = this.part("from");
      if (this.sheet) { this.unlay(); this.draw(); if (this.was) this.view.goTo({ camera: this.was }); this.say(t("The scene is back where it was.")); return; }
      if (!v || !v.cam || !v.one.ready || !v.one.element) return;
      const C = S.engine(), scene = this.view.engine.scene, cam = v.cam, ground = await this.ground(cam), corners = this.corners(cam, ground), image = v.one.element;
      if (this.viewer !== v || v.cam !== cam) return;
      const flat = corners.flatMap(p => [p.x, p.y, p.z]);
      // A large photograph is made the size a texture can be.
      const k = Math.min(1, 4096 / Math.max(image.naturalWidth, image.naturalHeight)), canvas = document.createElement("canvas");
      canvas.width = Math.round(image.naturalWidth * k); canvas.height = Math.round(image.naturalHeight * k);
      canvas.getContext("2d").drawImage(image, 0, 0, canvas.width, canvas.height);
      this.sheet = scene.primitives.add(new C.Primitive({
        asynchronous: false,
        geometryInstances: new C.GeometryInstance({ geometry: new C.Geometry({
          attributes: {
            position: new C.GeometryAttribute({ componentDatatype: C.ComponentDatatype.DOUBLE, componentsPerAttribute: 3, values: new Float64Array(flat) }),
            st: new C.GeometryAttribute({ componentDatatype: C.ComponentDatatype.FLOAT, componentsPerAttribute: 2, values: new Float32Array([0, 1, 1, 1, 1, 0, 0, 0]) }),
          },
          indices: new Uint16Array([0, 2, 1, 0, 3, 2]), primitiveType: C.PrimitiveType.TRIANGLES, boundingSphere: C.BoundingSphere.fromPoints(corners) }) }),
        appearance: new C.MaterialAppearance({ flat: true, faceForward: true, translucent: true, materialSupport: C.MaterialAppearance.MaterialSupport.TEXTURED,
          renderState: { depthTest: { enabled: false }, depthMask: false, blending: C.BlendingState.ALPHA_BLEND, cull: { enabled: false } },
          material: C.Material.fromType("Image", { image: canvas, color: C.Color.WHITE.withAlpha(Number(this.box.querySelector("#scoiShare").value) / 100) }) }),
      }));
      this.was = this.view.camera;
      button.textContent = "Back to where I was";
      this.part("over").hidden = false;
      this.draw();
      const [lon, lat] = degrees(cam.x, cam.y), a = O.anglesOf(cam);
      this.view.engine.camera.flyTo({ destination: C.Cartesian3.fromDegrees(lon, lat, ground + cam.height),
        orientation: { heading: a.heading * RAD, pitch: (a.pitch - 90) * RAD, roll: a.roll * RAD }, duration: matchMedia("(prefers-reduced-motion: reduce)").matches ? 0 : 1.2 });
      this.say(t("The scene is seen from the camera, with its picture over it."));
    }

    /** Takes the picture off the scene. */
    unlay() {
      if (!this.sheet) return;
      this.view.engine.scene.primitives.remove(this.sheet);
      this.sheet = null;
      const button = this.part("from");
      button.textContent = "Look from the camera";
      this.part("over").hidden = true;
      this.view.engine.scene.requestRender();
    }

    shut() {
      this.turn++;
      if (this.sheet) this.unlay();
      const v = this.viewer;
      this.viewer = null;
      this.measured = null;
      if (v) { v.end(); this.wide(false); }
      if (this.box) { this.part("picture").hidden = true; this.part("look").hidden = true; }
      this.draw();
    }
    clear() { this.at = null; if (this.box) { this.shut(); this.tell(t("Click a place to see the best picture of it.")); } }
    end() { if (this.box) { this.shut(); this.view.engine.dataSources.remove(this.marks, true); this.marks = null; this.box = null; } }
  }

  root.GraticulaSceneImagery = { create: o => new SceneImagery(o) };
})(window);
