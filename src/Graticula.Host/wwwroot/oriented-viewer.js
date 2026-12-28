/*
  The oriented imagery viewer — ADR-374: one photograph, round picture or video from a camera of an oriented imagery layer,
  with the place that was asked about marked in it, the other pictures of that place, the next picture each way, what the
  map draws laid over it, and measuring and drawing in it.

  oriented-core.js has the arithmetic; this file draws and listens. The page that shows it gives a `host`: how a picture
  is fetched, what the ground's height is, what to lay over it and where a drawn feature goes (webmap-oriented.js). A frame
  is an element turned and moved by a transform, a round picture is drawn by WebGL, and one canvas over either holds every
  mark, placed by the picture's own pixels.
*/
(function (root) {
  "use strict";

  const O = root.GraticulaOriented, RAD = Math.PI / 180;
  const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));
  const still = () => matchMedia("(prefers-reduced-motion: reduce)").matches;

  // ------------------------------------------------------------------------------------------------ a round picture

  const VERTEX = "#version 300 es\nin vec2 p; out vec2 v; void main() { v = p; gl_Position = vec4(p, 0., 1.); }";
  const FRAGMENT = `#version 300 es
precision highp float;
in vec2 v; out vec4 c; uniform sampler2D t; uniform vec2 look, tan2, field;
void main() {
  vec3 f = vec3(cos(look.y) * cos(look.x), cos(look.y) * sin(look.x), sin(look.y));
  vec3 r = vec3(-sin(look.x), cos(look.x), 0.), u = vec3(-sin(look.y) * cos(look.x), -sin(look.y) * sin(look.x), cos(look.y));
  vec3 d = normalize(f + v.x * tan2.x * r + v.y * tan2.y * u);
  vec2 at = vec2(atan(d.y, d.x) / field.x + .5, .5 - asin(d.z) / field.y);
  c = at.x < 0. || at.x > 1. || at.y < 0. || at.y > 1. ? vec4(.12, .14, .16, 1.) : textureLod(t, at, 0.);
}`;

  function sphere(canvas) {
    const gl = canvas.getContext("webgl2", { alpha: false, preserveDrawingBuffer: false });
    if (!gl) return null;
    const program = gl.createProgram();
    for (const [kind, text] of [[gl.VERTEX_SHADER, VERTEX], [gl.FRAGMENT_SHADER, FRAGMENT]]) {
      const s = gl.createShader(kind);
      gl.shaderSource(s, text); gl.compileShader(s); gl.attachShader(program, s);
    }
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS)) return null;
    gl.useProgram(program);
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
    const p = gl.getAttribLocation(program, "p");
    gl.enableVertexAttribArray(p);
    gl.vertexAttribPointer(p, 2, gl.FLOAT, false, 0, 0);
    gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
    for (const [k, v] of [[gl.TEXTURE_MIN_FILTER, gl.LINEAR], [gl.TEXTURE_MAG_FILTER, gl.LINEAR], [gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE], [gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE]]) gl.texParameteri(gl.TEXTURE_2D, k, v);
    const at = name => gl.getUniformLocation(program, name), most = gl.getParameter(gl.MAX_TEXTURE_SIZE);
    return {
      fill(source, w, h) {
        let from = source;
        // A graphics card has a largest picture; a larger one is made that size first.
        if (w > most || h > most) {
          const k = Math.min(most / w, most / h);
          from = document.createElement("canvas");
          from.width = Math.floor(w * k); from.height = Math.floor(h * k);
          from.getContext("2d").drawImage(source, 0, 0, from.width, from.height);
        }
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGB, gl.RGB, gl.UNSIGNED_BYTE, from);
      },
      draw(look, tan, field) {
        gl.viewport(0, 0, canvas.width, canvas.height);
        gl.uniform2f(at("look"), look.az, look.el); gl.uniform2f(at("tan2"), tan[0], tan[1]); gl.uniform2f(at("field"), field[0], field[1]);
        gl.drawArrays(gl.TRIANGLES, 0, 3);
      },
      end() { const lose = gl.getExtension("WEBGL_lose_context"); if (lose) lose.loseContext(); },
    };
  }

  // ------------------------------------------------------------------------------------------------ one picture

  /** A picture to look around in: what it shows, where a pixel of it is on the screen, and what is pressed in it. */
  class Picture {
    constructor(box, on) {
      this.box = box;
      this.on = on;
      box.innerHTML = '<div class="oiv-under"></div><canvas class="oiv-marks" aria-hidden="true"></canvas>';
      this.under = box.firstElementChild;
      this.marks = box.lastElementChild;
      this.ready = false;
      this.pointers = new Map();
      this.watch = new ResizeObserver(() => { this.measure(); this.redraw(); });
      this.watch.observe(box);
      this.listen();
      this.measure();
    }

    measure() { this.W = this.box.clientWidth || 1; this.H = this.box.clientHeight || 1; }

    /** Shows a picture. `element` is an image or a video that knows its size. */
    put(element, { pano, turn = 0, cam, keep = false }) {
      const same = keep && this.ready && this.pano === pano;
      this.clear();
      this.element = element;
      this.w = element.naturalWidth || element.videoWidth;
      this.h = element.naturalHeight || element.videoHeight;
      this.pano = pano;
      this.cam = cam;
      if (pano) {
        this.canvas = document.createElement("canvas");
        this.under.append(this.canvas);
        this.ball = sphere(this.canvas);
        if (!this.ball) throw new Error(this.on.t("This browser cannot draw round pictures."));
        this.ball.fill(element, this.w, this.h);
        if (!same) this.look = { az: 0, el: 0, fov: 75 };
      } else {
        this.under.append(element);
        if (!same) { this.at = { x: this.w / 2, y: this.h / 2, scale: 0, turn: turn * RAD }; }
      }
      this.ready = true;
      this.redraw();
    }

    clear() {
      if (this.ball) this.ball.end();
      this.ball = null;
      this.canvas = null;
      this.element = null;
      this.under.replaceChildren();
      this.ready = false;
    }

    end() { this.watch.disconnect(); this.clear(); cancelAnimationFrame(this.frame); }

    /** The scale at which the whole picture is seen. */
    whole() {
      const c = Math.abs(Math.cos(this.at.turn)), s = Math.abs(Math.sin(this.at.turn));
      return Math.min(this.W / (this.w * c + this.h * s), this.H / (this.w * s + this.h * c));
    }

    get scale() { return this.at.scale || this.whole(); }

    tangents() { const y = Math.tan(this.look.fov * RAD / 2) * Math.min(1, this.H / this.W), x = y * this.W / this.H; return [x, y]; }

    /** Where a pixel of the picture is on the screen, or null for one behind the reader. */
    toScreen(x, y) {
      if (!this.ready) return null;
      if (!this.pano) {
        const k = this.scale, c = Math.cos(this.at.turn), s = Math.sin(this.at.turn), dx = (x - this.at.x) * k, dy = (y - this.at.y) * k;
        return [this.W / 2 + dx * c - dy * s, this.H / 2 + dx * s + dy * c];
      }
      const az = (x / this.w - 0.5) * this.cam.hfov * RAD - this.look.az, el = (0.5 - y / this.h) * this.cam.v * RAD, e = this.look.el;
      const f = Math.cos(el) * Math.cos(az), r = Math.cos(el) * Math.sin(az), u = Math.sin(el);
      const ahead = f * Math.cos(e) + u * Math.sin(e), up = u * Math.cos(e) - f * Math.sin(e), [tx, ty] = this.tangents();
      return ahead < 0.05 ? null : [this.W / 2 * (1 + r / ahead / tx), this.H / 2 * (1 - up / ahead / ty)];
    }

    /** The pixel of the picture at a place on the screen. */
    fromScreen(sx, sy) {
      if (!this.pano) {
        const k = this.scale, c = Math.cos(this.at.turn), s = Math.sin(this.at.turn), dx = (sx - this.W / 2) / k, dy = (sy - this.H / 2) / k;
        return [this.at.x + dx * c + dy * s, this.at.y - dx * s + dy * c];
      }
      const [tx, ty] = this.tangents(), a = (2 * sx / this.W - 1) * tx, b = (1 - 2 * sy / this.H) * ty, e = this.look.el;
      const f = Math.cos(e) - b * Math.sin(e), u = Math.sin(e) + b * Math.cos(e), n = Math.hypot(f, a, u);
      let az = (Math.atan2(a, f) + this.look.az) / RAD;
      az = ((az + 180) % 360 + 360) % 360 - 180;
      return [(az / this.cam.hfov + 0.5) * this.w, (0.5 - Math.asin(u / n) / RAD / this.cam.v) * this.h];
    }

    holds(p) { return p[0] >= 0 && p[1] >= 0 && p[0] <= this.w && p[1] <= this.h; }

    /** The part of a frame that is seen, as left, top, right and bottom pixels. */
    seen() {
      const c = [[0, 0], [this.W, 0], [this.W, this.H], [0, this.H]].map(p => this.fromScreen(...p));
      return [Math.max(0, Math.min(...c.map(p => p[0]))), Math.max(0, Math.min(...c.map(p => p[1]))), Math.min(this.w, Math.max(...c.map(p => p[0]))), Math.min(this.h, Math.max(...c.map(p => p[1])))];
    }

    /** Brings a pixel to the middle. */
    centre(x, y) {
      if (this.pano) { this.look.az = (x / this.w - 0.5) * this.cam.hfov * RAD; this.look.el = clamp((0.5 - y / this.h) * this.cam.v * RAD, -1.5, 1.5); } else { this.at.x = clamp(x, 0, this.w); this.at.y = clamp(y, 0, this.h); }
      this.redraw();
    }

    zoom(by, sx = this.W / 2, sy = this.H / 2) {
      if (!this.ready) return;
      if (this.pano) this.look.fov = clamp(this.look.fov / by, 10, 110);
      else {
        const p = this.fromScreen(sx, sy), least = this.whole(), k = clamp(this.scale * by, least, Math.max(8, least));
        this.at.scale = k <= least * 1.0001 ? 0 : k;
        if (!this.at.scale) { this.at.x = this.w / 2; this.at.y = this.h / 2; } else {
          const q = this.toScreen(...p);
          this.pan(sx - q[0], sy - q[1]);
        }
      }
      this.redraw();
    }

    pan(dx, dy) {
      if (!this.ready) return;
      if (this.pano) {
        const [tx, ty] = this.tangents();
        this.look.az -= Math.atan(2 * dx / this.W * tx);
        this.look.el = clamp(this.look.el + Math.atan(2 * dy / this.H * ty), -1.5, 1.5);
      } else {
        const k = this.scale, c = Math.cos(this.at.turn), s = Math.sin(this.at.turn);
        this.at.x = clamp(this.at.x - (dx * c + dy * s) / k, 0, this.w);
        this.at.y = clamp(this.at.y - (-dx * s + dy * c) / k, 0, this.h);
      }
      this.redraw();
    }

    turn(degrees) { if (this.ready && !this.pano) { this.at.turn += degrees * RAD; this.redraw(); } }

    reset() {
      if (!this.ready) return;
      if (this.pano) this.look = { az: 0, el: 0, fov: 75 };
      else this.at = { x: this.w / 2, y: this.h / 2, scale: 0, turn: (this.cam.turn || 0) * RAD };
      this.redraw();
    }

    redraw() {
      if (this.frame) return;
      this.frame = requestAnimationFrame(() => { this.frame = 0; this.draw(); });
    }

    draw() {
      const k = Math.min(2, devicePixelRatio || 1);
      for (const c of [this.marks, this.canvas]) if (c && (c.width !== Math.round(this.W * k) || c.height !== Math.round(this.H * k))) { c.width = Math.round(this.W * k); c.height = Math.round(this.H * k); }
      const ctx = this.marks.getContext("2d");
      ctx.setTransform(k, 0, 0, k, 0, 0);
      ctx.clearRect(0, 0, this.W, this.H);
      if (!this.ready) return;
      if (this.pano) {
        if (this.element.videoWidth && this.element.readyState >= 2) this.ball.fill(this.element, this.w, this.h);
        this.ball.draw(this.look, this.tangents(), [this.cam.hfov * RAD, this.cam.v * RAD]);
      } else {
        const s = this.scale, st = this.element.style;
        st.width = `${this.w}px`; st.height = `${this.h}px`;
        st.transform = `translate(${this.W / 2}px, ${this.H / 2}px) rotate(${this.at.turn}rad) scale(${s}) translate(${-this.at.x}px, ${-this.at.y}px)`;
        this.element.classList.toggle("sharp", s > 3);
      }
      this.on.draw(ctx, this);
      this.on.moved(this);
    }

    listen() {
      const at = e => { const b = this.box.getBoundingClientRect(); return [e.clientX - b.left, e.clientY - b.top]; };
      this.box.addEventListener("pointerdown", e => {
        if (!this.ready || e.button || e.target.closest("button")) return;
        this.box.setPointerCapture(e.pointerId);
        const p = at(e);
        this.pointers.set(e.pointerId, p);
        this.press = this.pointers.size === 1 ? { from: p, moved: false, held: this.on.grab(this, p) } : null;
      });
      this.box.addEventListener("pointermove", e => {
        const p = at(e), was = this.pointers.get(e.pointerId);
        if (!was) { if (this.ready) this.on.over(this, p); return; }
        if (this.pointers.size === 2) {
          const other = [...this.pointers].find(([id]) => id !== e.pointerId)[1], far = (a, b) => Math.hypot(a[0] - b[0], a[1] - b[1]);
          this.zoom(clamp(far(p, other) / Math.max(1, far(was, other)), 0.5, 2), (p[0] + other[0]) / 2, (p[1] + other[1]) / 2);
          this.pan((p[0] - was[0]) / 2, (p[1] - was[1]) / 2);
        } else if (this.press) {
          if (!this.press.moved && Math.hypot(p[0] - this.press.from[0], p[1] - this.press.from[1]) < 4) return;
          this.press.moved = true;
          if (this.press.held) this.on.drag(this, this.press.held, p); else this.pan(p[0] - was[0], p[1] - was[1]);
        }
        this.pointers.set(e.pointerId, p);
      });
      const up = e => {
        if (!this.pointers.delete(e.pointerId)) return;
        const press = this.press;
        this.press = null;
        if (press && !press.moved && e.type === "pointerup") this.on.press(this, at(e), e.detail);
      };
      this.box.addEventListener("pointerup", up);
      this.box.addEventListener("pointercancel", up);
      this.box.addEventListener("dblclick", e => { if (this.ready && !e.target.closest("button")) this.on.twice(this, at(e)); });
      this.box.addEventListener("wheel", e => { if (!this.ready) return; e.preventDefault(); this.zoom(Math.exp(-clamp(e.deltaY, -200, 200) / 400), ...at(e)); }, { passive: false });
      this.box.addEventListener("keydown", e => {
        if (e.target !== this.box || !this.ready || e.ctrlKey || e.metaKey || e.altKey) return;
        const step = 60, keys = { ArrowLeft: () => this.pan(step, 0), ArrowRight: () => this.pan(-step, 0), ArrowUp: () => this.pan(0, step), ArrowDown: () => this.pan(0, -step),
          "+": () => this.zoom(1.5), "=": () => this.zoom(1.5), "-": () => this.zoom(1 / 1.5), 0: () => this.reset() };
        const does = this.on.key(this, e) || keys[e.key];
        if (!does) return;
        e.preventDefault();
        does();
      });
    }
  }

  // ------------------------------------------------------------------------------------------------ the viewer

  const MODES = {
    distance: { label: "Ground distance", how: "Press two or more places on the ground. Press twice, or Shift and Enter, at the last one.", least: 2 },
    area: { label: "Ground area", how: "Press the corners of the area on the ground. Press twice, or Shift and Enter, at the last one.", least: 3 },
    height: { label: "Height above ground", how: "Press the foot of the object on the ground, then its top.", least: 2, most: 2 },
    location: { label: "Surface location", how: "Press a place on the ground to read its coordinates.", least: 1, most: 1 },
    distance2: { label: "Triangulated distance", how: "Draw the line in the first picture, then move its points in the second picture to the same places.", least: 2, two: true },
    area2: { label: "Triangulated area", how: "Draw the area in the first picture, then move its corners in the second picture to the same places.", least: 3, two: true },
    location2: { label: "Triangulated location", how: "Press the place in the first picture, then move the mark in the second picture to the same place.", least: 1, most: 1, two: true },
  };
  const LENGTHS = { m: ["Meters", 1, "m"], km: ["Kilometers", 1e-3, "km"], ft: ["Feet", 1 / 0.3048, "ft"], yd: ["Yards", 1 / 0.9144, "yd"], mi: ["Miles", 1 / 1609.344, "mi"] };
  const AREAS = { m: ["Square meters", 1, "m²"], ha: ["Hectares", 1e-4, "ha"], km: ["Square kilometers", 1e-6, "km²"], ft: ["Square feet", 1 / 0.09290304, "ft²"], ac: ["Acres", 1 / 4046.8564224, "ac"] };
  const RED = "#d0021b", BLUE = "#1565d8", AMBER = "#ffb300";
  const WAYS = [["ahead", "Next picture ahead", "M12 5l7 9h-14z"], ["right", "Next picture on the right", "M19 12l-9 7v-14z"], ["behind", "Next picture behind", "M12 19l7-9h-14z"], ["left", "Next picture on the left", "M5 12l9 7v-14z"]];
  const icon = d => `<svg class="i" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="${d}"/></svg>`;

  let made = 0;

  class Viewer {
    constructor(box, host) {
      this.box = box;
      this.host = host;
      this.t = host.t;
      this.id = `oiv${++made}`;
      this.cameras = [];
      this.properties = {};
      this.found = [];
      this.place = null;
      this.cam = null;
      this.drawer = null;
      this.look = { brightness: 100, contrast: 100, sharpness: 0 };
      this.keep = { heading: false, pitch: false };
      this.unit = { length: "m", area: "m" };
      this.turn = 0;
      this.settled = new Set();
      this.held = null;
      this.urls = [];
      this.small = new Map();
      this.over = [];
      this.build();
    }

    build() {
      const b = (does, label, d, more = "") => `<button type="button" class="oiv-b" data-oiv="${does}" aria-label="${label}" title="${label}"${more}>${icon(d)}</button>`;
      const text = (does, label, d) => `<button type="button" class="oiv-b oiv-t" data-oiv="${does}" title="${label}" aria-pressed="false">${icon(d)}<span>${label}</span></button>`;
      this.box.classList.add("oiv");
      this.box.innerHTML = `<div class="oiv-head"><h2 class="oiv-title" tabindex="-1"></h2><span class="oiv-when"></span><span class="fill"></span>
          ${this.host.wide ? b("wide", "Make the picture larger", "M14 4h6v6M20 4l-7 7M10 20H4v-6M4 20l7-7", ' aria-pressed="false"') : ""}${b("close", "Close the picture", "M6 6l12 12M18 6L6 18")}</div>
        <div class="oiv-bar" role="toolbar" aria-label="Picture tools">
          ${b("back", "Previous picture", "M15 5l-7 7 7 7")}${b("next", "Next picture", "M9 5l7 7-7 7")}<span class="oiv-count"></span>
          ${text("images", "Pictures", "M12 3a9 9 0 100 18 9 9 0 000-18M12 3v18M3 12h18")}${text("adjust", "Adjust", "M4 7h10M18 7h2M4 17h2M10 17h10M16 4.500v5M8 14.500v5")}
          ${text("popup", "Pop-up", "M4 5h16v11H9l-4 4v-4H4z")}${text("measure", "Measure", "M3 16L16 3l5 5L8 21zM8 11l2 2M11 8l2 2M14 5l2 2")}${text("capture", "Draw", "M4 20l4-1L20 7l-3-3L5 16zM14 7l3 3")}
          <span class="fill"></span><span class="oiv-group">${b("out", "Zoom out", "M5 12h14")}${b("in", "Zoom in", "M5 12h14M12 5v14")}${b("turn", "Turn the picture a quarter", "M20 12a8 8 0 11-2.500-5.800M20 3v4h-4")}${b("reset", "Show the whole picture", "M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5")}</span></div>
        <p class="oiv-tell" role="status" hidden></p>
        <div class="oiv-body"><div class="oiv-stages">
          <div class="oiv-stage" tabindex="0" role="application" aria-label="Picture"></div><div class="oiv-stage oiv-second" tabindex="0" role="application" aria-label="Second picture" hidden></div>
          <div class="oiv-ways" role="group" aria-label="Go to a picture nearby">${WAYS.map(([w, label, d]) => `<button type="button" class="oiv-way ${w}" data-oiv="way" data-way="${w}" aria-label="${label}" title="${label}" hidden><svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" fill="currentColor"/></svg></button>`).join("")}</div>
          <div class="oiv-video" hidden><button type="button" class="oiv-b" data-oiv="play"></button><input type="range" class="oiv-seek" min="0" max="1000" value="0" aria-label="Place in the video"><span class="oiv-time"></span>
            <button type="button" class="oiv-b" data-oiv="mute" aria-pressed="false" aria-label="Mute the sound" title="Mute the sound">${icon("M4 9v6h4l5 4V5L8 9zM17 9a4 4 0 010 6")}</button><input type="range" class="oiv-loud" min="0" max="100" value="100" aria-label="Volume"></div>
          <p class="oiv-says" hidden></p></div>
        <div class="oiv-drawer" hidden></div></div><p class="sr oiv-live" role="status" aria-live="polite"></p>
        <svg width="0" height="0" class="oiv-filters" aria-hidden="true"><filter id="${this.id}-sharp" x="0" y="0" width="100%" height="100%"><feConvolveMatrix order="3" preserveAlpha="true" edgeMode="duplicate" kernelMatrix="0 0 0 0 1 0 0 0 0"/></filter></svg>`;
      this.q = s => this.box.querySelector(s);
      const on = {
        t: this.t, draw: (ctx, pic) => this.paint(ctx, pic), moved: pic => { if (pic === this.one) this.host.moved?.(this); },
        press: (pic, p) => this.pressed(pic, p), over: (pic, p) => { this.pointer = { pic, p }; if (this.points && this.points.length) pic.redraw(); },
        twice: (pic, p) => { if (this.tool()) this.finish(); else pic.zoom(2, ...p); }, grab: (pic, p) => this.grab(pic, p), drag: (pic, held, p) => this.drag(pic, held, p),
        key: (pic, e) => this.keyed(pic, e),
      };
      this.one = new Picture(this.q(".oiv-stage"), on);
      this.two = new Picture(this.q(".oiv-second"), on);
      this.box.addEventListener("click", e => this.clicked(e));
      this.box.addEventListener("change", e => this.changed(e));
      this.box.addEventListener("input", e => this.typed(e));
    }

    say(text) { this.q(".oiv-live").textContent = text; }

    /** What the reader sees in the picture's place: a wait or a refusal; nothing when it is empty. */
    show_(text, bad = false, again = null) {
      const p = this.q(".oiv-says");
      p.hidden = !text; p.classList.toggle("bad", bad);
      // The button beside it says what to do; the sentence only what happened.
      p.textContent = again && text === this.t("The server could not be reached. Try again.") ? this.t("The server could not be reached.") : text || "";
      if (again) { const b = document.createElement("button"); b.type = "button"; b.className = "tiny"; b.textContent = this.t("Try again"); b.addEventListener("click", () => { this.one.box.focus(); again(); }); p.append(document.createElement("br"), b); }
    }

    /** A sentence of the page's about the pictures — none shows a place, how many do — said and shown over the picture. */
    tell(text, bad = false) { const p = this.q(".oiv-tell"); p.hidden = !text; p.textContent = text || ""; p.classList.toggle("bad", bad); }

    // ---------------------------------------------------------------------------------------- which picture

    /** The cameras to choose from, and their layer's properties. */
    set(cameras, properties) {
      this.cameras = cameras;
      this.properties = properties || {};
      this.order = O.sequence(cameras, this.properties);
      this.search();
    }

    /** The place that was asked about, in Web Mercator, or null. */
    ask(place) { this.place = place; this.search(); }

    search() { this.found = this.place ? O.showing(this.cameras, this.place[0], this.place[1], this.properties) : []; this.drawBar(); if (this.drawer === "images") this.drawDrawer(); }

    /** Opens a camera's picture. `second` puts it beside the first, for a triangulated measurement. */
    async open(cam, { second = false, look = null } = {}) {
      const turn = ++this.turn, pic = second ? this.two : this.one, video = O.isVideo(cam.type);
      if (!second) {
        this.failed = false;
        this.tell("");
        this.stop();
        this.points = null;
        this.over = [];
        if (!this.tool2()) this.splitUp(false);
        this.cam = cam;
        this.heights = null;
        this.depth = null;
        this.drawBar();
        this.host.opened?.(cam);
      }
      this.show_(this.t(video ? "Loading the video…" : "Loading the picture…"));
      const was = this.one.pano && this.one.ready ? O.wrap(this.heading()) : null;
      try {
        const blob = await this.host.picture(cam, video ? "video" : "image", share => { if (turn === this.turn) this.show_(this.t("Loading the video… {0}%", Math.round(share * 100))); });
        if (turn !== this.turn) return false;
        const url = URL.createObjectURL(blob), element = document.createElement(video ? "video" : "img");
        this.urls.push(url);
        if (video) { element.playsInline = true; element.preload = "auto"; } else { element.alt = ""; element.draggable = false; }
        await new Promise((yes, no) => {
          element.addEventListener(video ? "loadeddata" : "load", yes, { once: true });
          element.addEventListener("error", () => no(new Error(this.t(video ? "The browser cannot play this video." : "The browser cannot show this picture."))), { once: true });
          element.src = url;
        });
        if (turn !== this.turn) return false;
        const known = O.sized(cam, element.naturalWidth || element.videoWidth, element.naturalHeight || element.videoHeight);
        pic.put(element, { pano: known.pano, turn: known.turn, cam: known });
        this.filter(pic);
        if (second) this.cam2 = known; else this.cam = known;
        this.show_("");
      } catch (e) {
        if (turn !== this.turn) return false;
        pic.clear();
        pic.redraw();
        const why = this.t(e.message || String(e));
        this.show_(why, true, () => this.open(cam, { second, look }));
        this.say(why);
        // Nothing can be measured, drawn in or adjusted where there is no picture.
        if (!second) { this.failed = true; if (["measure", "capture", "adjust"].includes(this.drawer)) this.openDrawer(null); else this.drawBar(); }
        return false;
      }
      this.trim();
      if (second) { this.guess(); if (this.drawer === "measure") this.drawDrawer(); return true; }
      if (video) this.play(cam);
      this.aim(look, was);
      this.drawBar();
      if (this.drawer) this.drawDrawer();
      this.say(this.t("{0} is shown.", this.nameOf(this.cam)));
      const [heights, depth] = await Promise.all([this.host.heights?.(this.cam).catch(() => null), this.host.depth?.(this.cam).catch(() => null)]);
      if (turn !== this.turn) return true;
      this.heights = heights || null;
      // The ground under it is known now, so a camera with a height above the sea has one above the ground.
      if (heights && Number.isFinite(heights.ground) && this.cam.ground === null) {
        this.cam = O.sized(O.camera(cam.attributes, this.properties, cam, heights.ground), this.cam.w, this.cam.h);
        this.one.cam = this.cam;
      }
      this.depth = depth || null;
      await this.lay();
      if (this.tool2() && !second) { if (this.drawer === "measure") this.drawDrawer(); await this.second(); }
      return true;
    }

    /** Only the pictures shown now keep their bytes. */
    trim() {
      const used = [this.one, this.two].map(p => p.ready && p.element.src);
      for (const url of this.urls) if (!used.includes(url)) URL.revokeObjectURL(url);
      this.urls = this.urls.filter(u => used.includes(u));
    }

    /** Turns a round picture the way the reader goes, else to the place asked about, else to where they looked before. */
    aim(look, was) {
      if (!this.one.pano || !this.one.ready) return;
      const at = look === null && this.place && !this.cam.unknown ? this.spot(this.cam, this.place) : null, heading = look ?? was;
      if (at) this.one.centre(at.x, at.y);
      else if (heading !== null) { this.one.look.az = (O.wrap(heading - this.cam.heading + 180) - 180) * RAD; this.one.redraw(); }
    }

    /** Where a place of the map is in a camera's picture. */
    spot(cam, place, up = null) {
      const p = O.toFrame(cam, place[0], place[1]);
      p[2] = up ?? (this.heights && cam === this.cam ? this.heights(p[0], p[1]) : 0);
      return O.toImage(cam, p);
    }

    /** The heading the reader looks along. */
    heading() {
      if (!this.cam) return 0;
      if (!this.one.pano || !this.one.ready) return this.cam.heading;
      const e = O.ray(this.cam, ...this.one.fromScreen(this.one.W / 2, this.one.H / 2));
      return O.wrap(Math.atan2(e[0], e[1]) / RAD);
    }

    /** The outline on the ground of what is seen now, or null without a heading. */
    outline() {
      const pic = this.one;
      if (!pic.ready || !this.cam || this.cam.unknown) return null;
      if (!pic.pano) return O.footprint(this.cam, pic.at.scale ? pic.seen() : null);
      const [tx, ty] = pic.tangents(), e = O.ray(this.cam, ...pic.fromScreen(pic.W / 2, pic.H / 2));
      return O.footprint(O.build({ ...this.cam, heading: this.heading(), pitch: 90 + Math.asin(e[2]) / RAD, roll: 0, turn: 0, hfov: 2 * Math.atan(tx) / RAD, vfov: 2 * Math.atan(ty) / RAD, cover: 0, lens: null, w: pic.W, h: pic.H }));
    }

    nameOf(cam) {
      const said = O.field(cam.attributes, "name") || O.field(cam.attributes, "title"), path = O.field(cam.attributes, "imagePath");
      return String(said || (path && String(path).split(/[\\/]/).pop().split("?")[0]) || this.t("Picture {0}", cam.id));
    }

    whenOf(cam) {
      const raw = O.field(cam.attributes, "acquisitionDate"), d = raw === null || raw === undefined || raw === "" ? null : new Date(raw);
      return d && !Number.isNaN(d.getTime()) ? d.toLocaleString(document.documentElement.lang || undefined, { dateStyle: "medium", timeStyle: "short" }) : "";
    }

    /** The pictures Previous and Next go through: those of the place, or the whole layer's in its order. */
    line() { return this.place && this.found.length ? this.found.map(f => f.cam) : this.order || []; }

    drawBar() {
      const line = this.line(), at = this.cam ? line.findIndex(c => c.id === this.cam.id) : -1, set = (name, off) => { const b = this.q(`[data-oiv="${name}"]`); if (b) b.setAttribute("aria-disabled", String(off)); };
      this.q(".oiv-title").textContent = this.cam ? this.nameOf(this.cam) : "";
      this.q(".oiv-when").textContent = this.cam ? this.whenOf(this.cam) : "";
      this.q(".oiv-count").textContent = at >= 0 ? this.t("{0} of {1}", at + 1, line.length) : "";
      set("back", at <= 0);
      set("next", at < 0 ? !line.length : at >= line.length - 1);
      const pano = !!(this.cam && this.cam.pano), video = !!(this.cam && O.isVideo(this.cam.type));
      this.q('[data-oiv="turn"]').hidden = pano;
      // A round picture is drawn from its own texture, and its colours are left as they are (as ArcGIS's viewer does).
      this.q('[data-oiv="adjust"]').hidden = pano;
      this.q('[data-oiv="measure"]').hidden = video;
      this.q('[data-oiv="capture"]').hidden = video || !this.host.layers?.().length;
      this.q('[data-oiv="popup"]').hidden = !this.host.popup;
      for (const name of ["images", "adjust", "popup", "measure", "capture"]) { const b = this.q(`[data-oiv="${name}"]`); b.setAttribute("aria-pressed", String(this.drawer === name)); b.setAttribute("aria-disabled", String(!!this.failed && ["adjust", "measure", "capture"].includes(name))); if (b.hidden && this.drawer === name) this.openDrawer(null); }
      this.drawWays();
    }

    drawWays() {
      this.near = this.cam && !O.isVideo(this.cam.type) ? O.neighbours(this.cameras, this.cam, this.heading(), this.keep) : [null, null, null, null];
      WAYS.forEach(([way], i) => { this.q(`.oiv-way.${way}`).hidden = !this.near[i] || !this.one.ready; });
    }

    step(by) {
      const line = this.line(), at = this.cam ? line.findIndex(c => c.id === this.cam.id) : -1, to = line[at < 0 ? 0 : at + by];
      if (to) return this.open(to);
      this.say(this.t(by < 0 ? "This is the first picture." : "This is the last picture."));
      return null;
    }

    // ---------------------------------------------------------------------------------------- marks

    /** Reads again what the host lays over the picture. */
    async lay() {
      const turn = this.turn;
      if (!this.cam || this.cam.unknown || !this.host.overlay) { this.over = []; this.one.redraw(); return; }
      const over = await this.host.overlay(this.cam).catch(() => []);
      if (turn !== this.turn) return;
      this.over = over || [];
      this.one.redraw();
    }

    /** A line of the map in the picture, in pieces: a straight line on the ground may leave the picture and come back. */
    traced(pic, cam, line, closed) {
      const pieces = [];
      let piece = [];
      const put = p => { const at = this.spot(cam, p), s = at && pic.toScreen(at.x, at.y); if (s) piece.push(s); else if (piece.length) { pieces.push(piece); piece = []; } };
      const all = closed ? [...line, line[0]] : line;
      all.forEach((p, i) => {
        if (i) { const q = all[i - 1], n = Math.min(24, Math.ceil(Math.hypot(p[0] - q[0], p[1] - q[1]) * cam.k / 4)); for (let j = 1; j < n; j++) put([q[0] + (p[0] - q[0]) * j / n, q[1] + (p[1] - q[1]) * j / n]); }
        put(p);
      });
      if (piece.length) pieces.push(piece);
      return pieces;
    }

    paint(ctx, pic) {
      const cam = pic === this.one ? this.cam : this.cam2;
      if (!cam) return;
      const path = (points, close) => { ctx.beginPath(); points.forEach((p, i) => (i ? ctx.lineTo(...p) : ctx.moveTo(...p))); if (close) ctx.closePath(); };
      const dot = (p, r, fill, edge = "#fff") => { ctx.beginPath(); ctx.arc(p[0], p[1], r, 0, 7); ctx.fillStyle = fill; ctx.fill(); ctx.lineWidth = 2; ctx.strokeStyle = edge; ctx.stroke(); };
      ctx.lineJoin = ctx.lineCap = "round";

      if (pic === this.one) {
        this.dots = [];
        for (const one of this.over) {
          ctx.globalAlpha = one.opacity ?? 1;
          if (one.image) {
            const pts = one.image.map(p => pic.toScreen(...p)).filter(Boolean);
            if (one.kind === "point") pts.forEach(p => dot(p, 6, one.colour)); else { path(pts, one.kind === "area"); if (one.fill) { ctx.fillStyle = one.fill; ctx.fill(); } ctx.lineWidth = one.width || 3; ctx.strokeStyle = one.colour; ctx.stroke(); }
          } else if (one.kind === "point" || one.kind === "camera") {
            const at = this.spot(cam, one.at, one.at[2]), s = at && at.inside && pic.toScreen(at.x, at.y);
            if (!s) continue;
            if (one.picture) ctx.drawImage(one.picture, s[0] - one.picture.width / 4, s[1] - one.picture.height / 4, one.picture.width / 2, one.picture.height / 2); else dot(s, one.kind === "camera" ? 7 : one.size || 6, one.colour || BLUE);
            if (one.kind === "camera") this.dots.push({ s, cam: one.cam });
          } else for (const line of one.lines) {
            const pieces = this.traced(pic, cam, line, one.kind === "area");
            for (const p of pieces) { path(p, false); if (one.fill && pieces.length === 1) { ctx.fillStyle = one.fill; ctx.fill(); } ctx.lineWidth = one.width || 3; ctx.strokeStyle = one.colour; ctx.stroke(); }
          }
        }
        ctx.globalAlpha = 1;
      }

      // The place asked about: a red cross, as in the map.
      const at = this.place && !cam.unknown && this.spot(cam, this.place), s = at && at.inside && pic.toScreen(at.x, at.y);
      if (s) for (const [colour, width] of [["#fff", 6], [RED, 3]]) { ctx.lineWidth = width; ctx.strokeStyle = colour; path([[s[0] - 11, s[1]], [s[0] + 11, s[1]]]); ctx.stroke(); path([[s[0], s[1] - 11], [s[0], s[1] + 11]]); ctx.stroke(); }

      const points = pic === this.one ? this.points : this.points2;
      if (points && points.length) {
        const live = !this.done && pic === this.one && this.pointer && this.pointer.pic === pic && !this.full() ? [pic.fromScreen(...this.pointer.p)] : [];
        const drawn = this.tool() === "height" && live.length ? [this.plumb(points[0], live[0])] : live;
        const shown = [...points, ...drawn].map(p => pic.toScreen(...p)).filter(Boolean), area = this.shape() === "area";
        path(shown, area && shown.length > 2);
        if (area) { ctx.fillStyle = "rgba(255, 179, 0, .25)"; ctx.fill(); }
        for (const [colour, width] of [["rgba(20, 26, 32, .85)", 5], [AMBER, 2.5]]) { ctx.lineWidth = width; ctx.strokeStyle = colour; ctx.stroke(); }
        shown.forEach((p, i) => {
          if (pic === this.two && this.held && this.held.i === i) dot(p, 13, "rgba(255, 255, 255, .5)", "#14191f");
          dot(p, pic === this.two ? 8 : 5, pic === this.two && !this.settled.has(i) ? "#fff" : AMBER, "#14191f");
        });
        if (!this.done && pic === this.one) this.result(live.length ? [...points, ...drawn] : points, true);
      }

      // Where Enter presses, for a reader without a pointer.
      if (this.tool() && pic === this.one && document.activeElement === pic.box && pic.box.matches(":focus-visible")) {
        const c = [pic.W / 2, pic.H / 2];
        for (const [colour, width] of [["#fff", 4], ["#14191f", 2]]) { ctx.lineWidth = width; ctx.strokeStyle = colour; path([[c[0] - 14, c[1]], [c[0] + 14, c[1]]]); ctx.stroke(); path([[c[0], c[1] - 14], [c[0], c[1] + 14]]); ctx.stroke(); }
      }
    }

    // ---------------------------------------------------------------------------------------- pressing in it

    /** What a press in the picture does now: a measurement, a drawing, or nothing. */
    tool() { return this.drawer === "measure" ? this.mode || "distance" : this.drawer === "capture" ? "capture" : null; }
    tool2() { return this.drawer === "measure" && !!MODES[this.mode || "distance"].two; }
    shape() { const t = this.tool(); return t === "capture" ? this.sketch || "point" : /^area/.test(t || "") ? "area" : /^location/.test(t || "") ? "point" : "line"; }
    most() { const t = this.tool(); return t === "capture" ? (this.shape() === "point" ? 1 : Infinity) : (MODES[t] || {}).most || Infinity; }
    least() { const t = this.tool(); return t === "capture" ? { point: 1, line: 2, area: 3 }[this.shape()] : (MODES[t] || {}).least || 1; }
    full() { return (this.points || []).length >= this.most(); }

    pressed(pic, p) {
      if (!this.tool()) {
        const near = (this.dots || []).find(d => pic === this.one && Math.hypot(d.s[0] - p[0], d.s[1] - p[1]) < 14);
        if (near) this.open(near.cam);
        return;
      }
      // A point of the second picture that is pressed without being moved is where it should be.
      if (pic === this.two && this.points2) { const held = this.grab(pic, p); if (held) this.settle(held.i); return; }
      if (pic !== this.one) return;
      const at = pic.fromScreen(...p);
      if (!pic.holds(at)) return;
      if (this.done || !this.points) { this.points = []; this.points2 = null; this.done = false; }
      if (this.tool() === "height" && this.points.length) { this.points.push(this.plumb(this.points[0], at)); this.finish(); return; }
      // The second press of a double press is where the first was.
      const last = this.points[this.points.length - 1], l = last && pic.toScreen(...last);
      if (l && Math.hypot(l[0] - p[0], l[1] - p[1]) < 5) return;
      if (this.tool() !== "capture" && !this.tool2() && !this.ground(at)) { this.say(this.t("There is no ground at that place in the picture.")); this.note(this.t("There is no ground at that place in the picture."), true); return; }
      this.points.push(at);
      if (this.full()) this.finish(); else { pic.redraw(); this.say(this.t("Point {0}.", this.points.length)); }
    }

    /** A point of the second picture is where the reader wants it; the figure is shown once every one is. */
    settle(i) {
      this.settled.add(i);
      this.held = null;
      this.two.redraw();
      this.result(this.points, false);
      const left = this.points.length - this.settled.size;
      this.say(!left && this.last ? this.last : this.t(left === 1 ? "1 point is left to move." : "{0} points are left to move.", left));
    }

    /** The keyboard in the second picture: Enter takes the next point, the arrows move it and Enter puts it down. */
    keyed2(pic, e) {
      const n = this.points2.length;
      if (e.key === "Enter") return () => {
        if (this.held) { this.settle(this.held.i); return; }
        const free = this.points2.findIndex((_, i) => !this.settled.has(i)), i = free >= 0 ? free : ((this.lastHeld ?? -1) + 1) % n;
        this.held = { i, from: [...this.points2[i]] };
        this.lastHeld = i;
        pic.centre(...this.points2[i]);
        this.say(this.t("Point {0} of {1}. Move it with the arrow keys, and press Enter to put it down.", i + 1, n));
      };
      const way = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[e.key];
      if (this.held && way) return () => {
        const s = pic.toScreen(...this.points2[this.held.i]), by = e.shiftKey ? 10 : 1;
        if (s) this.drag(pic, this.held, [s[0] + way[0] * by, s[1] + way[1] * by]);
      };
      if (this.held && e.key === "Escape") return () => { this.points2[this.held.i] = this.held.from; this.held = null; pic.redraw(); this.say(this.t("The point is back where it was.")); };
      return null;
    }

    keyed(pic, e) {
      if (pic === this.two && this.tool2() && this.points2) { const does = this.keyed2(pic, e); if (does) return does; }
      if (e.key === "Enter" && e.shiftKey && this.done && this.tool()) return () => {};
      if (e.key === "Enter" && this.tool()) return () => { this.pressed(pic, [pic.W / 2, pic.H / 2]); if (e.shiftKey) this.finish(); };
      if (e.key === " " && this.cam && O.isVideo(this.cam.type)) return () => this.toggle();
      if (e.key === "Backspace" && this.points && this.points.length && !this.done) return () => { this.points.pop(); pic.redraw(); this.say(this.t("The last point was taken back.")); };
      if (e.key === "Escape" && this.points && this.points.length) return () => this.again();
      return null;
    }

    grab(pic, p) {
      const points = pic === this.two ? this.points2 : this.done && this.points;
      if (!points || !this.tool()) return null;
      const i = points.findIndex(q => { const s = pic.toScreen(...q); return s && Math.hypot(s[0] - p[0], s[1] - p[1]) < 16; });
      return i < 0 ? null : { i };
    }

    drag(pic, held, p) {
      const points = pic === this.two ? this.points2 : this.points, at = pic.fromScreen(...p);
      if (pic === this.two) this.settled.add(held.i);
      points[held.i] = this.tool() === "height" && held.i ? this.plumb(points[0], at) : [clamp(at[0], 0, pic.w), clamp(at[1], 0, pic.h)];
      if (this.tool() === "height" && !held.i) this.points[1] = this.plumb(points[0], this.points[1]);
      pic.redraw();
      this.result(this.points, false);
    }

    /** The place on the ground, or on what a depth picture knows, at a pixel of the first picture; null for sky. */
    ground(at, cam = this.cam) {
      const d = this.depth;
      if (d && cam.id === this.cam.id) {
        const m = O.depthAt(d, at[0] / cam.w, at[1] / cam.h);
        if (m !== null) return O.toDepth(cam, at[0], at[1], m);
      }
      return O.toGround(cam, at[0], at[1], this.heights);
    }

    /** The pixel straight above a foot that is nearest to one: a height goes up, wherever the pointer strays. */
    plumb(foot, at) {
      const f = this.ground(foot), up = f && O.heightAt(this.cam, f, at[0], at[1]), p = up !== null && f && O.toImage(this.cam, [f[0], f[1], f[2] + up]);
      return p ? [p.x, p.y] : at;
    }

    again() { this.points = null; this.points2 = null; this.settled = new Set(); this.held = null; this.done = false; this.one.redraw(); this.two.redraw(); this.note(""); this.answer(null); }

    finish() {
      if (!this.tool() || !this.points || this.done) return;
      if (this.points.length < this.least()) { this.note(this.t("Press at least {0} places.", this.least()), true); return; }
      this.note("");
      this.done = true;
      if (this.tool() === "capture") { this.answer(null); this.drawDrawer(); this.say(this.t("The drawing is ready to save.")); } else {
        if (this.tool2()) this.guess();
        this.result(this.points, false);
        if (this.tool2() && this.points2) { this.say(this.t(this.points.length === 1 ? "Now move the mark in the second picture to the same place." : "Now move the points in the second picture to the same places.")); }
        else if (this.last) this.say(this.last);
        this.q(".oiv-result")?.scrollIntoView({ block: "nearest" });
      }
      this.one.redraw();
    }

    // ---------------------------------------------------------------------------------------- two pictures

    splitUp(on) {
      if (this.q(".oiv-second").hidden === !on) return;
      this.q(".oiv-second").hidden = !on;
      this.q(".oiv-stages").classList.toggle("two", on);
      if (!on) { this.two.clear(); this.cam2 = null; this.points2 = null; }
      for (const p of [this.one, this.two]) { p.measure(); p.redraw(); }
    }

    /** The second picture: of the same place, seen from about 45 degrees to the side of the first. */
    async second() {
      this.splitUp(true);
      const from = this.found.find(f => f.cam.id === this.cam.id), others = this.found.filter(f => f.cam.id !== this.cam.id && !f.cam.unknown);
      if (!from || !others.length) { this.note(this.t("Press a place in the map that two pictures show, then measure it here."), true); return; }
      const best = [...others].sort((a, b) => Math.abs(O.apart(a.bearing, from.bearing) - 45) - Math.abs(O.apart(b.bearing, from.bearing) - 45))[0];
      await this.open(best.cam, { second: true });
    }

    /** Where the first picture's points are likely to be in the second one: on the ground, or as far as the place is. */
    guess() {
      if (!this.points || !this.done || !this.cam2) return;
      const p = this.place && O.toFrame(this.cam, ...this.place), away = p ? Math.hypot(p[0], p[1], this.cam.height) : this.cam.far / 2;
      this.points2 = this.points.map(at => {
        const g = O.toGround(this.cam, at[0], at[1], this.heights), f = g && Math.hypot(g[0], g[1]) < away * 2 ? g : O.toDepth(this.cam, at[0], at[1], away);
        const up = f[2] + (this.cam.ground !== null && this.cam2.ground !== null ? this.cam.ground - this.cam2.ground : 0), q = O.toImage(this.cam2, O.toFrame(this.cam2, ...O.toMap(this.cam, f), up));
        return q ? [clamp(q.x, 8, this.cam2.w - 8), clamp(q.y, 8, this.cam2.h - 8)] : [this.cam2.w / 2, this.cam2.h / 2];
      });
      this.settled = new Set();
      this.held = null;
      this.two.redraw();
      this.result(this.points, false);
    }

    // ---------------------------------------------------------------------------------------- results

    number(v, digits = 2) { return Number(v).toLocaleString(document.documentElement.lang || undefined, { maximumFractionDigits: v >= 1000 ? Math.min(1, digits) : digits }); }
    length(m) { const u = LENGTHS[this.unit.length]; return this.t(`{0} ${u[2]}`, this.number(m * u[1], this.unit.length === "km" || this.unit.length === "mi" ? 4 : 2)); }
    areaText(m) { const u = AREAS[this.unit.area]; return this.t(`{0} ${u[2]}`, this.number(m * u[1], this.unit.area === "km" ? 6 : 2)); }

    /** Measures what is drawn and writes it: the figure, how far it may be out, and where it is. */
    result(points, live) {
      const mode = this.tool();
      if (!mode || mode === "capture" || !points || points.length < Math.min(2, this.least())) { return; }
      const t = this.t, two = this.tool2(), rows = [];
      let places, gap = 0, angle = 0;
      if (two) {
        if (!this.done || !this.points2 || !this.cam2) return;
        // Where the points were put to start with is a guess, and a guess is not a measurement.
        const left = points.length - this.settled.size;
        if (left > 0) {
          this.answer(null);
          this.note(t(points.length === 1 ? "Now move the mark in the second picture to the same place." : "Now move the points in the second picture to the same places.") + " " + t("Press one that is right already, or Enter to take each with the keyboard."));
          return;
        }
        this.note("");
        const met = points.map((p, i) => O.meet(this.cam, p[0], p[1], this.cam2, this.points2[i][0], this.points2[i][1]));
        if (met.some(m => !m)) { this.last = t("The two pictures do not meet at every point. Move the points in the second picture."); this.answer([[t("Result"), this.last]]); return; }
        places = met.map(m => m.at);
        gap = Math.max(...met.map(m => m.gap)); angle = Math.min(...met.map(m => m.angle));
      } else {
        places = points.map(p => this.ground(p));
        if (mode === "height") places = [places[0]];
        if (places.some(p => !p)) { if (!live) this.answer([[t("Result"), t("One of the points shows no ground.")]]); return; }
      }
      const deviations = O.accuracyOf(this.cam.attributes, this.properties);
      const out = measure => (deviations && !two && !live ? O.uncertainty(this.cam, deviations, measure) : null);
      const grounds = c => { const g = points.map(p => this.ground(p, c)); return g.some(p => !p) ? null : g; };
      const plus = (v, write, u, digits = 2) => (!v ? "" : v * u[1] < 10 ** -digits / 2 ? ` ± < ${this.t(`{0} ${u[2]}`, this.number(10 ** -digits, digits))}` : ` ± ${write(v)}`);
      const length = [v => this.length(v), LENGTHS[this.unit.length], this.unit.length === "km" || this.unit.length === "mi" ? 4 : 2], extent = [v => this.areaText(v), AREAS[this.unit.area], this.unit.area === "km" ? 6 : 2];
      let said;
      if (/^distance/.test(mode)) {
        const m = O.lengthOf(places);
        said = this.length(m) + plus(out(c => { const g = grounds(c); return g && O.lengthOf(g); }), ...length);
        rows.push([t("Distance"), said]);
        if (two) { const s = O.slopeOf(places[0], places[places.length - 1]); rows.push([t("Slope"), `${this.number(s.slope, 1)}°`], [t("Azimuth"), `${this.number(s.azimuth, 1)}°`]); }
      } else if (/^area/.test(mode)) {
        if (places.length < 3) return;
        said = this.areaText(O.areaOf(places)) + plus(out(c => { const g = grounds(c); return g && O.areaOf(g); }), ...extent);
        rows.push([t("Area"), said], [t("Perimeter"), this.length(O.lengthOf([...places, places[0]]))]);
      } else if (mode === "height") {
        const top = points[1], h = O.heightAt(this.cam, places[0], top[0], top[1]);
        if (h === null) return;
        said = this.length(h) + plus(out(c => { const f = this.ground(points[0], c); return f && O.heightAt(c, f, top[0], top[1]); }), ...length);
        rows.push([t("Height"), said]);
      } else {
        const [x, y] = O.toMap(this.cam, places[0]), lon = x / 6378137 / RAD, lat = Math.atan(Math.sinh(y / 6378137)) / RAD;
        said = `${lat.toFixed(7)}, ${lon.toFixed(7)}`;
        rows.push([t("Latitude, longitude"), said]);
        const off = out(c => this.ground(points[0], c));
        if (off) rows.push([t("May be out by"), this.length(off)]);
        if (this.cam.ground !== null) rows.push([t("Elevation"), this.length(this.cam.ground + places[0][2])]);
        this.copied = said;
      }
      if (two) rows.push([t("Angle between the pictures"), `${this.number(angle, 0)}°`], [t("The two pictures miss each other by"), this.length(gap)]);
      this.last = `${rows[0][0]}: ${said}`;
      this.answer(rows);
      if (!live) this.host.measured?.(places.map(p => O.toMap(this.cam, p)), this.shape());
    }

    answer(rows) {
      const box = this.q(".oiv-result");
      if (!rows) { this.last = null; this.host.measured?.([], null); }
      if (box) box.innerHTML = rows ? `<dl>${rows.map(([k, v]) => `<div><dt>${esc(k)}</dt><dd dir="auto">${esc(v)}</dd></div>`).join("")}</dl>${/^location/.test(this.tool() || "") && this.copied ? `<button type="button" class="tiny" data-oiv="copy">Copy coordinates</button>` : ""}` : "";
    }

    note(text, bad = false) { const p = this.q(".oiv-note"); if (p) { if (p.textContent !== text) p.textContent = text; p.classList.toggle("bad", bad); } if (bad && text) this.say(text); }

    // ---------------------------------------------------------------------------------------- the drawer beside it

    openDrawer(name) {
      const had = this.drawer;
      this.drawer = name;
      if (had !== name) { this.points = null; this.points2 = null; this.done = false; this.host.measured?.([], null); }
      this.q(".oiv-drawer").hidden = !name;
      if (!this.tool2()) this.splitUp(false);
      this.roomy();
      this.drawBar();
      this.drawDrawer();
      if (this.tool2() && !this.cam2 && this.cam) this.second();
      this.one.redraw();
    }

    /** On a small screen two pictures under each other need the whole of it; it is given back when they are done. */
    roomy() {
      const b = this.q('[data-oiv="wide"]'), needs = this.tool2() && matchMedia("(max-width: 760px)").matches;
      if (!b || needs === !!this.widened) return;
      const on = b.getAttribute("aria-pressed") === "true";
      if (needs ? !on : on) { b.setAttribute("aria-pressed", String(needs)); this.host.wide(needs); this.widened = needs; } else this.widened = false;
    }

    drawDrawer() {
      const box = this.q(".oiv-drawer"), draw = { images: this.imagesMarkup, adjust: this.adjustMarkup, popup: this.popupMarkup, measure: this.measureMarkup, capture: this.captureMarkup }[this.drawer];
      if (!draw) { box.innerHTML = ""; return; }
      const key = box.contains(document.activeElement) && document.activeElement.dataset.key;
      box.innerHTML = draw.call(this);
      if (key) box.querySelector(`[data-key="${CSS.escape(key)}"]`)?.focus();
      if (this.drawer === "images") this.fillSmall();
      if (this.drawer === "popup" && this.cam) this.host.popup(this.cam, box.querySelector(".oiv-popup"));
      if (this.drawer === "measure") this.result(this.points, false);
    }

    imagesMarkup() {
      const t = this.t, found = this.found;
      if (!this.place) return `<h3>Pictures</h3><p class="hint">Press a place in the map to see every picture that shows it.</p>${this.waysMarkup()}`;
      if (!found.length) return `<h3>Pictures</h3><p class="hint">No picture of this layer shows that place.</p>${this.waysMarkup()}`;
      const around = O.compass(found), R = 88, from = ["{0} north of the place", "{0} east of the place", "{0} south of the place", "{0} west of the place"];
      const arc = (q, i) => {
        const a = (q * 90 - 135) * RAD, b = a + Math.PI / 2, r0 = R * i / 3, r1 = R * (i + 1) / 3, at = (r, w) => `${(100 + r * Math.cos(w)).toFixed(1)} ${(100 + r * Math.sin(w)).toFixed(1)}`;
        const here = around.filter(f => f.quarter === q && f.ring === i), d = `M${at(r0, a)} L${at(r1, a)} A${r1} ${r1} 0 0 1 ${at(r1, b)} L${at(r0, b)} A${r0} ${r0} 0 0 0 ${at(r0, a)}`;
        return `<path d="${d}" class="${here.length ? "has" : ""}"${here.length ? ` data-oiv="segment" data-id="${here[0].cam.id}"` : ""}/>`;
      };
      const dots = around.map(f => {
        const w = (f.bearing - 90) * RAD, r = f.out * (R - 8), x = 100 + r * Math.cos(w), y = 100 + r * Math.sin(w), on = this.cam && f.cam.id === this.cam.id, h = (f.cam.heading - 90) * RAD;
        const looks = on && !f.cam.unknown ? `<path class="look" d="M${x.toFixed(1)} ${y.toFixed(1)}L${(x + 22 * Math.cos(h - 0.4)).toFixed(1)} ${(y + 22 * Math.sin(h - 0.4)).toFixed(1)}L${(x + 22 * Math.cos(h + 0.4)).toFixed(1)} ${(y + 22 * Math.sin(h + 0.4)).toFixed(1)}Z"/>` : "";
        return `${looks}<circle cx="${x.toFixed(1)}" cy="${y.toFixed(1)}" r="${on ? 6 : 5}" class="${on ? "on" : ""}" data-oiv="segment" data-id="${f.cam.id}"/>`;
      }).join("");
      // A direction's first letter as the language counts letters, or its last where another direction has the first: ش and ق.
      const first = w => (typeof Intl !== "undefined" && Intl.Segmenter ? [...new Intl.Segmenter().segment(t(w))][0].segment : t(w).charAt(0));
      const letter = w => (w !== "North" && ["North", "South", "West"].some(o => o !== w && first(o) === first(w)) ? t(w).slice(-1) : first(w));
      // The compass is for the pointer; the list under it says the same and is what the keyboard and a screen reader use.
      return `<h3>Pictures</h3><p class="hint">${esc(t("{0} pictures show this place. The best one is first.", found.length))}</p>
        <svg class="oiv-compass" viewBox="0 0 200 200" aria-hidden="true">${[0, 1, 2, 3].flatMap(q => [2, 1, 0].map(i => arc(q, i))).join("")}${[["North", 100, 9], ["East", 193, 104], ["South", 100, 199], ["West", 7, 104]].map(([n, x, y]) => `<text x="${x}" y="${y}" translate="no">${esc(letter(n))}</text>`).join("")}
          <path class="cross" d="M94 100h12M100 94v12"/>${dots}</svg>
        <ol class="oiv-list">${around.slice(0, 60).map(f => `<li><button type="button" data-oiv="pick" data-id="${f.cam.id}" data-key="pick${f.cam.id}" aria-pressed="${!!(this.cam && f.cam.id === this.cam.id)}"><span class="oiv-small" data-small="${f.cam.id}"></span>
          <span><b>${esc(this.nameOf(f.cam))}</b><span class="lkind">${esc(t(from[f.quarter], `\u2068${this.length(f.away)}\u2069`))}</span>${this.whenOf(f.cam) ? `<span class="lkind">${esc(this.whenOf(f.cam))}</span>` : ""}</span></button></li>`).join("")}</ol>
        ${around.length > 60 ? `<p class="hint">${esc(t("The first {0} are listed.", 60))}</p>` : ""}${this.waysMarkup()}`;
    }

    waysMarkup() {
      return this.cam && !this.cam.pano ? `<fieldset class="oiv-keep"><legend>When going to a picture nearby</legend>
        <label class="check"><input type="checkbox" data-oiv-keep="heading" data-key="kh"${this.keep.heading ? " checked" : ""}> <span>Keep looking the same way</span></label>
        <label class="check"><input type="checkbox" data-oiv-keep="pitch" data-key="kp"${this.keep.pitch ? " checked" : ""}> <span>Keep the same tilt</span></label></fieldset>` : "";
    }

    /** The small pictures of the list, asked for as they come into view, four at a time. */
    fillSmall() {
      if (!this.host.small) return;
      if (this.eye) this.eye.disconnect();
      const queue = [];
      let busy = 0;
      const next = async () => {
        if (busy >= 4 || !queue.length) return;
        busy++;
        const box = queue.shift(), id = Number(box.dataset.small);
        try {
          if (!this.small.has(id)) { const cam = this.cameras.find(c => c.id === id); this.small.set(id, cam && !O.isVideo(cam.type) ? URL.createObjectURL(await this.host.small(cam)) : ""); }
          const src = this.small.get(id);
          if (src) { const img = new Image(); img.alt = ""; img.src = src; box.replaceChildren(img); }
        } catch { this.small.set(id, ""); }
        busy--;
        next();
      };
      this.eye = new IntersectionObserver(seen => { for (const s of seen) if (s.isIntersecting) { this.eye.unobserve(s.target); queue.push(s.target); next(); } }, { root: this.q(".oiv-drawer") });
      for (const box of this.q(".oiv-drawer").querySelectorAll("[data-small]")) this.eye.observe(box);
    }

    adjustMarkup() {
      const row = (name, label, lo, hi) => `<label class="oiv-slide"><span>${label}</span><input type="range" min="${lo}" max="${hi}" step="5" value="${this.look[name]}" data-oiv-look="${name}" data-key="${name}"></label>`;
      return `<h3>Adjust</h3>${row("brightness", "Brightness", 20, 250)}${row("contrast", "Contrast", 20, 300)}${row("sharpness", "Sharpness", 0, 100)}
        <p class="hint">Kept for the pictures you open next.</p><button type="button" class="tiny" data-oiv="plain">Reset</button>`;
    }

    popupMarkup() { return `<h3>Pop-up</h3><div class="oiv-popup"></div>`; }

    measureMarkup() {
      const mode = this.mode || "distance", known = this.cam && !this.cam.unknown, option = (v, label, on) => `<option value="${v}"${on ? " selected" : ""}>${label}</option>`;
      if (!known) return `<h3>Measure</h3><p class="hint">Nobody knows which way this camera looked, so nothing can be measured in its picture.</p>`;
      const area = /^area/.test(mode), units = area ? AREAS : LENGTHS, unit = area ? this.unit.area : this.unit.length;
      // Under the picture the drawer is a few lines high: there the figure comes first.
      const small = this.box.clientWidth <= 760, answer = `<p class="hint oiv-note" role="status"></p><div class="oiv-result"></div>`;
      return `<h3>Measure</h3>${small ? answer : ""}<label class="stacked"><span>What to measure</span><select data-oiv-mode data-key="mode">${Object.entries(MODES).map(([k, m]) => option(k, m.label, k === mode)).join("")}</select></label>
        <label class="stacked"><span>${area ? "Units for areas" : "Units for lengths"}</span><select data-oiv-unit="${area ? "area" : "length"}" data-key="unit">${Object.entries(units).map(([k, u]) => option(k, u[0], k === unit)).join("")}</select></label>
        ${MODES[mode].two && this.cam2 ? `<label class="stacked"><span>Second picture</span><select data-oiv-second data-key="second">${this.found.filter(f => f.cam.id !== this.cam.id && !f.cam.unknown).map(f => option(f.cam.id, esc(this.nameOf(f.cam)), f.cam.id === this.cam2.id)).join("")}</select></label>` : ""}
        <p class="hint">${MODES[mode].how}</p>${small ? "" : answer}<button type="button" class="tiny" data-oiv="again" data-key="again">New measurement</button>
        ${O.accuracyOf(this.cam.attributes, this.properties) ? "" : `<p class="hint">The layer does not say how accurate its cameras are, so how far a figure may be out is not known.</p>`}
        ${this.heights || this.cam.ground !== null ? "" : `<p class="hint">The layer names no elevation, so the ground is taken to be level.</p>`}`;
    }

    captureMarkup() {
      const layers = this.host.layers?.() || [], chosen = layers.find(l => l.id === this.target) || layers[0], known = this.cam && !this.cam.unknown;
      if (!known) return `<h3>Draw</h3><p class="hint">Nobody knows which way this camera looked, so a drawing in its picture has no place on the map.</p>`;
      if (!chosen) return "";
      this.target = chosen.id;
      const kinds = chosen.shape === "point" ? ["point", "line", "area"] : [chosen.shape], words = { point: "Point", line: "Line", area: "Area" };
      if (!kinds.includes(this.sketch)) this.sketch = kinds[0];
      return `<h3>Draw</h3><label class="stacked"><span>Layer</span><select data-oiv-target data-key="target">${layers.map(l => `<option translate="no" value="${esc(l.id)}"${l === chosen ? " selected" : ""}>${esc(l.title)}</option>`).join("")}</select></label>
        ${kinds.length > 1 ? `<label class="stacked"><span>Shape in the picture</span><select data-oiv-sketch data-key="sketch">${kinds.map(k => `<option value="${k}"${k === this.sketch ? " selected" : ""}>${words[k]}</option>`).join("")}</select></label>
        ${this.sketch === "point" ? "" : `<p class="hint">The layer holds points: the map shows the middle of the shape, and this picture shows the shape.</p>`}` : ""}
        <p class="hint">Draw in the picture. Press twice, or Shift and Enter, at the last point.</p><p class="hint oiv-note" role="status"></p>
        <div class="row"><button type="button" class="primary" data-oiv="keep" data-key="keepit" aria-disabled="${!this.done}">Save to the layer</button><button type="button" class="tiny" data-oiv="again" data-key="again">Start again</button></div>`;
    }

    async save() {
      if (!this.done || !this.points || this.saving) return;
      const places = this.points.map(p => this.ground(p));
      if (places.some(p => !p)) { this.note(this.t("Part of the drawing shows no ground, so it has no place on the map."), true); return; }
      this.saving = true;
      const button = this.q('[data-oiv="keep"]');
      button?.setAttribute("aria-busy", "true");
      this.note(this.t("Saving…"));
      this.say(this.t("Saving…"));
      try {
        await this.host.save(this.target, { cam: this.cam, shape: this.sketch, places: places.map(p => O.toMap(this.cam, p)), pixels: this.points.map(p => p.map(v => Math.round(v * 10) / 10)) });
        this.again();
        this.drawDrawer();
        this.note(this.t("Saved."));
        this.say(this.t("Saved."));
        await this.lay();
      } catch (e) { this.note(this.t("Not saved: {0}", this.t(e.message || String(e))), true); } finally { this.saving = false; button?.removeAttribute("aria-busy"); }
    }

    filter(pic) {
      if (!pic.ready || pic.pano) return;
      const { brightness, contrast, sharpness } = this.look, k = sharpness / 50;
      this.q("feConvolveMatrix").setAttribute("kernelMatrix", `0 ${-k} 0 ${-k} ${1 + 4 * k} ${-k} 0 ${-k} 0`);
      pic.element.style.filter = brightness === 100 && contrast === 100 && !sharpness ? "" : `brightness(${brightness}%) contrast(${contrast}%)${sharpness ? ` url("#${this.id}-sharp")` : ""}`;
    }

    // ---------------------------------------------------------------------------------------- video

    /** Every camera of one video: where it was while it was filmed. */
    track(cam) {
      const path = O.field(cam.attributes, "videoPath") || O.field(cam.attributes, "imagePath");
      const all = this.cameras.filter(c => (O.field(c.attributes, "videoPath") || O.field(c.attributes, "imagePath")) === path);
      const when = c => { const s = Number(O.field(c.attributes, "offsetFromStart")); if (Number.isFinite(s) && O.field(c.attributes, "offsetFromStart") !== null) return s; const d = O.field(c.attributes, "acquisitionDate"); return (typeof d === "number" ? d : Date.parse(d)) / 1000; };
      const timed = all.map(c => ({ cam: c, at: when(c) })).filter(f => Number.isFinite(f.at)).sort((a, b) => a.at - b.at), first = timed.length ? timed[0].at : 0;
      const known = timed.some(f => O.field(f.cam.attributes, "offsetFromStart") > 0);
      return timed.map(f => ({ cam: f.cam, at: known ? f.at : f.at - first }));
    }

    play(cam) {
      const v = this.one.element;
      this.film = this.track(cam);
      this.q(".oiv-video").hidden = false;
      const mine = this.film.find(f => f.cam.id === cam.id);
      if (mine && mine.at > 0 && mine.at < v.duration) v.currentTime = mine.at;
      const tick = () => { if (this.one.element !== v) return; this.follow(v); if (!v.paused) requestAnimationFrame(tick); };
      for (const e of ["play", "pause", "seeked", "ended"]) v.addEventListener(e, tick);
      v.addEventListener("timeupdate", () => this.follow(v));
      v.volume = this.q(".oiv-loud").value / 100;
      this.follow(v);
    }

    follow(v) {
      if (this.one.element !== v || !this.film) return;
      const clock = s => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, "0")}`, at = v.currentTime, button = this.q('[data-oiv="play"]'), says = v.paused ? "Play the video" : "Pause the video";
      if (button.dataset.says !== says) { button.dataset.says = says; button.innerHTML = icon(v.paused ? "M7 4l13 8-13 8z" : "M8 5v14M16 5v14"); button.setAttribute("aria-label", this.t(says)); button.title = this.t(says); }
      const seek = this.q(".oiv-seek");
      if (document.activeElement !== seek || !v.paused) seek.value = v.duration ? Math.round(at / v.duration * 1000) : 0;
      const text = `${clock(at)} / ${clock(v.duration || 0)}`;
      seek.setAttribute("aria-valuetext", text);
      this.q(".oiv-time").textContent = text;
      const now = this.film.filter(f => f.at <= at + 0.001).pop() || this.film[0];
      if (now && now.cam.id !== this.cam.id) { this.cam = O.sized(now.cam, this.one.w, this.one.h); this.one.cam = this.cam; this.host.filmed?.(this.cam); }
      this.one.redraw();
    }

    toggle() { const v = this.one.element; if (v && v.play) { if (v.paused) v.play().catch(() => {}); else v.pause(); } }

    stop() { const v = this.one.element; if (v && v.pause) v.pause(); this.q(".oiv-video").hidden = true; this.film = null; }

    // ---------------------------------------------------------------------------------------- the page's events

    clicked(e) {
      const b = e.target.closest("[data-oiv]");
      if (!b || b.disabled || b.getAttribute("aria-disabled") === "true") return;
      const does = b.dataset.oiv, pick = () => { const cam = this.cameras.find(c => String(c.id) === b.dataset.id); if (cam) this.open(cam); };
      const acts = {
        close: () => this.host.close(), wide: () => { const on = b.getAttribute("aria-pressed") !== "true"; b.setAttribute("aria-pressed", String(on)); this.host.wide(on); },
        back: () => this.step(-1), next: () => this.step(1), in: () => this.eachPicture(p => p.zoom(1.5)), out: () => this.eachPicture(p => p.zoom(1 / 1.5)),
        turn: () => this.one.turn(90), reset: () => this.eachPicture(p => p.reset()), pick, segment: pick,
        way: () => { const i = WAYS.findIndex(w => w[0] === b.dataset.way), to = this.near[i]; if (to) this.open(to.cam, { look: this.heading() }).then(() => { if (b.hidden) this.one.box.focus(); }); },
        images: () => this.openDrawer(this.drawer === "images" ? null : "images"), adjust: () => this.openDrawer(this.drawer === "adjust" ? null : "adjust"),
        popup: () => this.openDrawer(this.drawer === "popup" ? null : "popup"), measure: () => this.openDrawer(this.drawer === "measure" ? null : "measure"), capture: () => this.openDrawer(this.drawer === "capture" ? null : "capture"),
        plain: () => { this.look = { brightness: 100, contrast: 100, sharpness: 0 }; this.filter(this.one); this.drawDrawer(); this.say(this.t("The picture is shown as it was taken.")); },
        again: () => { this.again(); if (this.drawer === "capture") this.drawDrawer(); }, keep: () => this.save(),
        copy: () => navigator.clipboard?.writeText(this.copied).then(() => this.say(this.t("The coordinates were copied.")), () => this.say(this.t("The coordinates could not be copied."))),
        play: () => this.toggle(), mute: () => { const v = this.one.element; if (v) { v.muted = !v.muted; b.setAttribute("aria-pressed", String(v.muted)); } },
      };
      acts[does]?.();
    }

    eachPicture(does) { does(this.one); if (this.two.ready) does(this.two); }

    changed(e) {
      const d = e.target.dataset;
      if ("oivMode" in d) { this.mode = e.target.value; this.again(); this.roomy(); this.drawDrawer(); if (this.tool2()) { if (!this.cam2) this.second(); } else this.splitUp(false); }
      else if ("oivSecond" in d) { const cam = this.cameras.find(c => String(c.id) === e.target.value); if (cam) this.open(cam, { second: true }); }
      else if (d.oivUnit) { this.unit[d.oivUnit] = e.target.value; this.result(this.points, false); }
      else if (d.oivKeep) { this.keep[d.oivKeep] = e.target.checked; this.drawWays(); }
      else if ("oivTarget" in d) { this.target = e.target.value; this.sketch = null; this.again(); this.drawDrawer(); }
      else if ("oivSketch" in d) { this.sketch = e.target.value; this.again(); this.drawDrawer(); }
    }

    typed(e) {
      const d = e.target.dataset, v = this.one.element;
      if (d.oivLook) { this.look[d.oivLook] = Number(e.target.value); this.filter(this.one); }
      else if (e.target.classList.contains("oiv-seek") && v && v.duration) { v.currentTime = e.target.value / 1000 * v.duration; }
      else if (e.target.classList.contains("oiv-loud") && v) { v.volume = e.target.value / 100; }
    }

    end() {
      this.turn++;
      this.stop();
      if (this.eye) this.eye.disconnect();
      this.one.end(); this.two.end();
      for (const url of [...this.urls, ...this.small.values()]) if (url) URL.revokeObjectURL(url);
      this.box.replaceChildren();
      this.box.classList.remove("oiv");
    }
  }

  root.GraticulaOrientedViewer = { create: (box, host) => new Viewer(box, host) };
})(window);
