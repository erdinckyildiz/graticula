/*
  Oriented imagery — ADR-374. Where a photograph looks, what ground it shows, and which photograph shows a place best.

  From the public descriptions of the oriented imagery table and of the web map specification's orientedImageryProperties:
  heading is clockwise from north, pitch is 0 straight down and 90 at the horizon, roll turns the image clockwise, -999 is
  a heading nobody knows, and a feature's own field is stronger than the layer's property.

  Every camera has a frame of its own in metres: x east, y north, z up, from the ground under the camera. A map place is Web
  Mercator, whose metres are the frame's divided by the cosine of the latitude. No page state and no fetch, so
  tests/studio-js runs it headless; oriented-viewer.js draws and webmap-oriented.js is Map Viewer's half.
*/
(function (root) {
  "use strict";

  const RAD = Math.PI / 180, R = 6378137;
  const num = v => (v === null || v === undefined || v === "" || !Number.isFinite(Number(v)) ? null : Number(v));
  const list = v => (Array.isArray(v) ? v : []);
  const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
  const mix = (...parts) => [0, 1, 2].map(i => parts.reduce((s, [k, v]) => s + k * v[i], 0));
  const unit = v => { const n = Math.hypot(...v) || 1; return v.map(c => c / n); };
  const wrap = a => ((a % 360) + 360) % 360;
  /** The smaller angle between two headings. */
  const apart = (a, b) => { const d = Math.abs(wrap(a) - wrap(b)); return Math.min(d, 360 - d); };

  /** What a kind of imagery is taken to be where neither the feature nor the layer says. Ours: no public table gives them. */
  const DEFAULTS = {
    Horizontal: { pitch: 90, hfov: 60, vfov: 40, near: 1, far: 50, height: 1.8 },
    Oblique: { pitch: 45, hfov: 60, vfov: 40, near: 5, far: 500, height: 100 },
    Nadir: { pitch: 0, hfov: 60, vfov: 40, near: 5, far: 500, height: 100 },
    360: { pitch: 90, hfov: 360, vfov: 180, near: 1, far: 50, height: 1.8 },
    Inspection: { pitch: 90, hfov: 60, vfov: 40, near: 0.1, far: 5, height: 1.8 },
  };
  const LIKE = { AerialFrameVideo: "Oblique", Aerial360Video: "360", TerrestrialFrameVideo: "Horizontal", Terrestrial360Video: "360" };
  /** What a layer itself says of its imagery: its document fills the rest in, for clients that need every property. */
  const saidOf = info => {
    const o = (info || {}).orientedImageryInfo, p = o && o.orientedImageryProperties;
    return p ? Object.fromEntries(Object.entries(p).filter(([name]) => !(o.assumed || []).includes(name))) : null;
  };
  const kindOf = type => (DEFAULTS[type] ? type : LIKE[type] || "Horizontal");
  const isVideo = type => /Video$/.test(type || "");

  /** A feature's value of a named field, whatever the case and the underscores a database gave the name. */
  function field(attributes, name) {
    const wanted = name.toLowerCase();
    for (const key in attributes) if (key.toLowerCase().replace(/_/g, "") === wanted) return attributes[key];
    return undefined;
  }

  /** The camera's axes in its frame: the way it looks, its right and its top. */
  function axes(heading, pitch, roll) {
    const h = heading * RAD, p = pitch * RAD, a = roll * RAD;
    const d = [Math.sin(h) * Math.sin(p), Math.cos(h) * Math.sin(p), -Math.cos(p)], r = [Math.cos(h), -Math.sin(h), 0];
    const u = [r[1] * d[2] - r[2] * d[1], r[2] * d[0] - r[0] * d[2], r[0] * d[1] - r[1] * d[0]];
    return { d, r: mix([Math.cos(a), r], [-Math.sin(a), u]), u: mix([Math.cos(a), u], [Math.sin(a), r]) };
  }

  /** The rotation of a Matrix field, or of Omega, Phi and Kappa: from the image's x, y and backwards to east, north and up. */
  function rotation(attributes) {
    const given = String(field(attributes, "matrix") ?? "").split(";").map(s => s.trim()).filter(Boolean).map(Number);
    const angles = ["omega", "phi", "kappa"].map(n => num(field(attributes, n)));
    let m = given.length === 9 && given.every(Number.isFinite) ? given : null;
    if (angles.every(a => a !== null)) {
      const [o, f, k] = angles.map(a => a * RAD), c = Math.cos, s = Math.sin;
      m = [c(f) * c(k), -c(f) * s(k), s(f),
        c(o) * s(k) + s(o) * s(f) * c(k), c(o) * c(k) - s(o) * s(f) * s(k), -s(o) * c(f),
        s(o) * s(k) - c(o) * s(f) * c(k), s(o) * c(k) + c(o) * s(f) * s(k), c(o) * c(f)];
    }
    return m && { r: [m[0], m[3], m[6]], u: [m[1], m[4], m[7]], d: [-m[2], -m[5], -m[8]] };
  }

  /** Heading, pitch and roll of a set of axes. */
  function anglesOf({ d, r }) {
    const pitch = Math.acos(Math.max(-1, Math.min(1, -d[2]))) / RAD;
    const level = Math.hypot(d[0], d[1]) > 1e-6;
    const heading = level ? wrap(Math.atan2(d[0], d[1]) / RAD) : wrap(Math.atan2(-r[1], r[0]) / RAD);
    const flat = axes(heading, pitch, 0);
    return { heading, pitch, roll: level ? Math.atan2(-dot(r, flat.u), dot(r, flat.r)) / RAD : 0 };
  }

  /**
   * A camera, from a feature's attributes, its layer's properties and its place.
   * @param at {x, y, z} in Web Mercator; z is a height above sea level when the point has one.
   * @param ground the ground's height above sea level under the camera, when it is known.
   */
  function camera(attributes, properties, at, ground = null) {
    const p = properties || {}, a = attributes || {};
    const of = (name, property) => num(field(a, name)) ?? num(p[property || name[0].toLowerCase() + name.slice(1)]);
    const type = field(a, "orientedImageryType") || p.orientedImageryType || "Horizontal", kind = kindOf(type), base = DEFAULTS[kind];
    const turned = rotation(a);
    const own = num(field(a, "cameraHeading")), said = own ?? num(p.cameraHeading);
    const measured = turned && own === null ? anglesOf(turned) : null;
    const unknown = !measured && (said === null || said <= -999);
    const known = ground ?? (num((p.elevationSource || {}).constantElevation));
    const above = num(at.z) !== null && known !== null ? at.z - known : null;
    const height = above !== null && above > 0 ? above : of("cameraHeight");
    return build({
      id: num(field(a, "objectid")) ?? num(field(a, "fid")), attributes: a, type, kind, unknown, x: at.x, y: at.y, z: num(at.z), ground: known,
      heading: measured ? measured.heading : unknown ? 0 : wrap(said),
      pitch: measured ? measured.pitch : of("cameraPitch") ?? base.pitch,
      roll: measured ? measured.roll : of("cameraRoll") ?? 0,
      turn: of("imageRotation") ?? 0,
      height: height !== null && height > 0 ? height : base.height,
      // A field of view of nothing is a field nobody filled in.
      hfov: of("horizontalFieldOfView") || base.hfov, vfov: of("verticalFieldOfView") || null, vfovElse: base.vfov,
      near: of("nearDistance") ?? base.near, far: of("farDistance") || base.far,
      cover: num(p.coveragePercent) ?? 0, lens: lensOf(a), w: 0, h: 0,
    });
  }

  /** The lens a precise survey gives: focal length, principal point, distortion and the way to pixels. Null without them. */
  function lensOf(a) {
    const n = name => num(field(a, name)), f = n("focalLength"), to = ["a0", "a1", "a2", "b0", "b1", "b2"].map(n);
    if (!f || to.some(v => v === null) || !(to[1] * to[5] - to[2] * to[4])) return null;
    const many = (name, count) => { const v = String(field(a, name) ?? "").split(";").map(Number); return Array.from({ length: count }, (_, i) => v[i] || 0); };
    return { f, to, px: n("principalX") || 0, py: n("principalY") || 0, k: many("radial", 3), p: many("tangential", 2) };
  }

  /** The derived half of a camera, again after one of its numbers changed. */
  function build(cam) {
    const pano = cam.hfov > 179;
    const w = cam.w || 4, h = cam.h || 3;
    // One field of view and a picture's shape give the other; the layer's wins when the picture is not there yet.
    const vfov = pano ? cam.vfov || cam.vfovElse || 180
      : cam.vfov || (cam.w ? 2 * Math.atan(Math.tan(cam.hfov * RAD / 2) * h / w) / RAD : cam.vfovElse) || 40;
    return { ...cam, ...axes(cam.heading, cam.pitch, cam.roll + cam.turn), pano, v: vfov, k: 1 / Math.cosh(cam.y / R) };
  }

  /** The same camera knowing its picture's size. */
  const sized = (cam, w, h) => build({ ...cam, w, h });

  // ------------------------------------------------------------------------------------------- between picture and ground

  function bend(lens, x, y) {
    const q = x * x + y * y, far = lens.k[0] * q + lens.k[1] * q * q + lens.k[2] * q * q * q;
    return [x * far + lens.p[0] * (q + 2 * x * x) + 2 * lens.p[1] * x * y, y * far + lens.p[1] * (q + 2 * y * y) + 2 * lens.p[0] * x * y];
  }

  /** The pixel a place of the frame is drawn at, from the picture's top left, or null for one behind the camera. */
  function toImage(cam, p) {
    const v = [p[0], p[1], p[2] - cam.height], ahead = dot(v, cam.d), right = dot(v, cam.r), up = dot(v, cam.u);
    const w = cam.w || 4, h = cam.h || 3, distance = Math.hypot(...v);
    if (cam.pano) {
      const az = Math.atan2(right, ahead) / RAD, el = Math.asin(Math.max(-1, Math.min(1, up / (distance || 1)))) / RAD;
      const x = (az / cam.hfov + 0.5) * w, y = (0.5 - el / cam.v) * h;
      return { x, y, distance, inside: x >= 0 && x <= w && y >= 0 && y <= h };
    }
    if (!(ahead > 1e-6)) return null;
    let x, y;
    if (cam.lens) {
      const l = cam.lens, s = w / (2 * (l.to[0] + 0.5)), X = l.f * right / ahead, Y = l.f * up / ahead, [dx, dy] = bend(l, X, Y), U = X + dx + l.px, V = Y + dy + l.py;
      x = (l.to[0] + l.to[1] * U + l.to[2] * V + 0.5) * s;
      y = (l.to[3] + l.to[4] * U + l.to[5] * V + 0.5) * s;
    } else {
      x = (right / ahead / Math.tan(cam.hfov * RAD / 2) + 1) / 2 * w;
      y = (1 - up / ahead / Math.tan(cam.v * RAD / 2)) / 2 * h;
    }
    return { x, y, distance, inside: x >= 0 && x <= w && y >= 0 && y <= h };
  }

  /** The way a pixel looks, one metre long. */
  function ray(cam, x, y) {
    const w = cam.w || 4, h = cam.h || 3;
    if (cam.pano) {
      const az = (x / w - 0.5) * cam.hfov * RAD, el = (0.5 - y / h) * cam.v * RAD;
      return mix([Math.cos(el) * Math.cos(az), cam.d], [Math.cos(el) * Math.sin(az), cam.r], [Math.sin(el), cam.u]);
    }
    if (cam.lens) {
      const l = cam.lens, [a0, a1, a2, b0, b1, b2] = l.to, s = w / (2 * (a0 + 0.5)), c = x / s - 0.5 - a0, r = y / s - 0.5 - b0, det = a1 * b2 - a2 * b1;
      const X = (b2 * c - a2 * r) / det - l.px, Y = (a1 * r - b1 * c) / det - l.py;
      let u = X, v = Y;
      for (let i = 0; i < 12; i++) { const [dx, dy] = bend(l, u, v); u = X - dx; v = Y - dy; }
      return unit(mix([1, cam.d], [u / l.f, cam.r], [v / l.f, cam.u]));
    }
    return unit(mix([1, cam.d], [(2 * x / w - 1) * Math.tan(cam.hfov * RAD / 2), cam.r], [(1 - 2 * y / h) * Math.tan(cam.v * RAD / 2), cam.u]));
  }

  /**
   * The ground a pixel shows, or null when it shows sky or ground too far to place.
   * @param heights the ground's height over the ground under the camera, at a place of the frame; level when it is absent.
   */
  function toGround(cam, x, y, heights = null) {
    const e = ray(cam, x, y), far = Math.max(cam.far * 20, 5000);
    const at = t => [e[0] * t, e[1] * t, cam.height + e[2] * t];
    if (!heights) {
      if (!(e[2] < -1e-6)) return null;
      const t = cam.height / -e[2];
      return t * Math.hypot(e[0], e[1]) > far ? null : at(t);
    }
    // Along the ray until it is under the ground, then between the last two steps.
    let last = 0, step = Math.max(0.5, cam.height / 8);
    for (let t = step; t <= far; step *= 1.04, t += step) {
      const p = at(t);
      if (p[2] <= heights(p[0], p[1])) {
        let lo = last, hi = t;
        for (let i = 0; i < 24; i++) { const m = (lo + hi) / 2, q = at(m); if (q[2] <= heights(q[0], q[1])) hi = m; else lo = m; }
        return at(hi);
      }
      last = t;
    }
    return null;
  }

  /** The place of a pixel whose distance from the camera a depth picture knows. */
  /**
   * What a depth picture says at a part of the picture (0 to 1 each way), or null for nothing. Between its pixels the
   * inverse is mixed, which is straight along a flat ground: a depth picture is coarser than its photograph, and one
   * pixel of it is metres of ground far from the camera. Across an edge, the nearest pixel is taken as it is.
   */
  function depthAt(d, u, v) {
    const x = Math.min(d.w - 1, Math.max(0, u * d.w - 0.5)), y = Math.min(d.h - 1, Math.max(0, v * d.h - 0.5)), i = Math.min(d.w - 2, Math.floor(x)), j = Math.min(d.h - 2, Math.floor(y));
    const at = (a, b) => d.data[b * d.w + a], ok = m => Number.isFinite(m) && m > 0, m = at(Math.round(x), Math.round(y));
    if (!ok(m)) return null;
    if (i < 0 || j < 0) return m;
    const four = [at(i, j), at(i + 1, j), at(i, j + 1), at(i + 1, j + 1)], a = x - i, b = y - j;
    if (!four.every(ok) || Math.max(...four) > 1.2 * Math.min(...four)) return m;
    return 1 / ((1 - b) * ((1 - a) / four[0] + a / four[1]) + b * ((1 - a) / four[2] + a / four[3]));
  }

  const toDepth = (cam, x, y, metres) => { const e = ray(cam, x, y); return [e[0] * metres, e[1] * metres, cam.height + e[2] * metres]; };

  const toMap = (cam, p) => [cam.x + p[0] / cam.k, cam.y + p[1] / cam.k];
  const toFrame = (cam, x, y, up = 0) => [(x - cam.x) * cam.k, (y - cam.y) * cam.k, up];

  /** How far up a vertical line from a place on the ground a pixel points: the height of what stands there. */
  function heightAt(cam, foot, x, y) {
    const e = ray(cam, x, y), c = [0, 0, cam.height], w = [foot[0] - c[0], foot[1] - c[1], foot[2] - c[2]], b = e[2], den = 1 - b * b;
    if (den < 1e-9) return null;
    return (b * dot(e, w) - w[2]) / den;
  }

  // ---------------------------------------------------------------------------------------------- the ground it shows

  /**
   * The outline of the ground a camera shows, in Web Mercator: what its picture's edge meets, no farther than its far
   * distance, larger or smaller by the layer's coverage percent. A round one where it looks everywhere or nobody knows where.
   */
  function footprint(cam, box = null) {
    let ring;
    if ((cam.pano && cam.hfov >= 359 && !box) || cam.unknown) {
      ring = Array.from({ length: 48 }, (_, i) => [cam.far * Math.sin(i * Math.PI / 24), cam.far * Math.cos(i * Math.PI / 24)]);
    } else {
      const w = cam.w || 4, h = cam.h || 3, [x0, y0, x1, y1] = box || [0, 0, w, h], n = 12, edge = [];
      const side = (ax, ay, bx, by) => { for (let i = 0; i < n; i++) edge.push([ax + (bx - ax) * i / n, ay + (by - ay) * i / n]); };
      side(x0, y1, x0, y0); side(x0, y0, x1, y0); side(x1, y0, x1, y1); side(x1, y1, x0, y1);
      let met = false;
      ring = edge.map(([x, y]) => {
        const e = ray(cam, x, y), level = Math.hypot(e[0], e[1]), t = e[2] < -1e-6 ? cam.height / -e[2] : Infinity;
        if (t * level <= cam.far) { met = true; return [e[0] * t, e[1] * t]; }
        return level > 1e-9 ? [e[0] / level * cam.far, e[1] / level * cam.far] : [0, 0];
      });
      // Nothing of it is on the ground within reach: the wedge it looks into, from the camera.
      if (!met) ring = [[0, 0], ...ring.slice(n, 2 * n + 1)];
    }
    if (cam.cover && !box) {
      const c = ring.reduce((s, p) => [s[0] + p[0] / ring.length, s[1] + p[1] / ring.length], [0, 0]), k = 1 + cam.cover / 100;
      ring = ring.map(p => [c[0] + (p[0] - c[0]) * k, c[1] + (p[1] - c[1]) * k]);
    }
    const out = ring.map(p => toMap(cam, p));
    out.push(out[0].slice());
    return out;
  }

  function within(ring, x, y) {
    let inside = false;
    for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) {
      const [xi, yi] = ring[i], [xj, yj] = ring[j];
      if ((yi > y) !== (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
    }
    return inside;
  }

  /** The cameras that show a place, the best first: near, and with the place toward the middle of the picture. */
  function showing(cameras, x, y, properties = {}) {
    const most = num(properties.maximumDistance) || Infinity, found = [];
    for (const cam of cameras) {
      const p = toFrame(cam, x, y), away = Math.hypot(p[0], p[1]);
      if (away > most || !within(footprint(cam), x, y)) continue;
      const at = cam.unknown ? null : toImage(cam, p), w = cam.w || 4, h = cam.h || 3;
      // In a round picture every place is as good as the middle; a picture nobody knows the heading of comes after the rest.
      const aside = cam.unknown ? 2 : cam.pano ? 0 : at ? Math.min(1.5, Math.hypot(2 * at.x / w - 1, 2 * at.y / h - 1)) : 1.5;
      found.push({ cam, away, bearing: wrap(Math.atan2(-p[0], -p[1]) / RAD), score: 0.6 * aside + 0.4 * Math.min(2, away / cam.far) });
    }
    return found.sort((a, b) => a.score - b.score || a.away - b.away);
  }

  /** The navigation tool's compass: each camera by its quarter as the place sees it, and which third of the way out it is. */
  function compass(found) {
    const most = Math.max(1e-6, ...found.map(f => f.away));
    return found.map(f => ({ ...f, quarter: Math.floor(wrap(f.bearing + 45) / 90), ring: Math.min(2, Math.floor(f.away / most * 2.9999)), out: f.away / most }));
  }

  /** The next camera each way from one: ahead, right, behind and left of where the reader looks. */
  function neighbours(cameras, cam, heading, { heading: keepHeading = false, pitch: keepPitch = false } = {}) {
    const out = [null, null, null, null];
    for (const other of cameras) {
      if (other.id === cam.id) continue;
      const p = toFrame(cam, other.x, other.y), away = Math.hypot(p[0], p[1]);
      if (away < 0.05) continue;
      if (!cam.pano && ((keepHeading && (other.unknown || apart(other.heading, cam.heading) > 30)) || (keepPitch && Math.abs(other.pitch - cam.pitch) > 15))) continue;
      const way = Math.floor(wrap(Math.atan2(p[0], p[1]) / RAD - heading + 45) / 90), aside = apart(Math.atan2(p[0], p[1]) / RAD - heading, way * 90);
      const cost = away * (1 + aside / 45);
      if (!out[way] || cost < out[way].cost) out[way] = { cam: other, away, cost };
    }
    return out;
  }

  /** The order pictures follow each other in: the layer's own fields, else a SequenceOrder, a date and the object id. */
  function sequence(cameras, properties = {}) {
    const said = list(properties.sequenceOrderFields).map(o => [o.field, o.order === "desc" ? -1 : 1]);
    if (!said.length && properties.sequenceOrderField) said.push([properties.sequenceOrderField, 1]);
    const by = said.length ? said : [["SequenceOrder", 1], ["AcquisitionDate", 1]];
    const bare = by.map(([f, s]) => [f.replace(/_/g, ""), s]);
    return [...cameras].sort((a, b) => {
      for (const [f, s] of bare) {
        const x = field(a.attributes, f) ?? null, y = field(b.attributes, f) ?? null;
        if (x === y) continue;
        if (x === null || y === null) return x === null ? 1 : -1;
        return s * (typeof x === "number" && typeof y === "number" ? x - y : String(x).localeCompare(String(y), undefined, { numeric: true }));
      }
      return (a.id ?? 0) - (b.id ?? 0);
    });
  }

  // ----------------------------------------------------------------------------------------------------- measuring

  const lengthOf = points => points.slice(1).reduce((s, p, i) => s + Math.hypot(p[0] - points[i][0], p[1] - points[i][1], p[2] - points[i][2]), 0);
  const areaOf = points => Math.abs(points.reduce((s, p, i) => { const q = points[(i + 1) % points.length]; return s + p[0] * q[1] - q[0] * p[1]; }, 0)) / 2;

  /** The standard deviations a layer or a feature gives: XY, camera height, heading, pitch, roll, near, far, elevation. */
  function accuracyOf(attributes, properties) {
    const said = field(attributes || {}, "orientationAccuracy") || (properties || {}).orientationAccuracy;
    if (!said) return null;
    const v = String(said).split(";").map(s => Number(s) || 0);
    return v.some(n => n > 0) ? v : null;
  }

  /** How far a measurement may be out: what each deviation alone changes in it, squared, added and rooted. */
  function uncertainty(cam, deviations, measure) {
    const was = measure(cam);
    if (was === null) return null;
    const change = cam2 => {
      const now = measure(cam2);
      return now === null ? 0 : Array.isArray(was) ? Math.hypot(...was.map((v, i) => v - now[i])) : was - now;
    };
    const [xy = 0, z = 0, heading = 0, pitch = 0, roll = 0, , , ground = 0] = deviations;
    const parts = [
      Array.isArray(was) ? xy : 0,
      z && change(build({ ...cam, height: cam.height + z })), heading && change(build({ ...cam, heading: cam.heading + heading })),
      pitch && change(build({ ...cam, pitch: cam.pitch + pitch })), roll && change(build({ ...cam, roll: cam.roll + roll })),
      ground && change(build({ ...cam, height: cam.height + ground })),
    ];
    return Math.sqrt(parts.reduce((s, p) => s + p * p, 0));
  }

  /** Where two cameras' rays pass each other closest, in the first one's frame, and how far apart they are there. */
  function meet(one, x1, y1, two, x2, y2) {
    const lift = (one.ground !== null && two.ground !== null ? two.ground - one.ground : 0) + two.height;
    const a = [0, 0, one.height], b = [(two.x - one.x) * one.k, (two.y - one.y) * one.k, lift];
    const u = ray(one, x1, y1), v = ray(two, x2, y2), w = [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
    const c = dot(u, v), den = 1 - c * c;
    if (den < 1e-6) return null;
    const s = (c * dot(v, w) - dot(u, w)) / den, t = (dot(v, w) - c * dot(u, w)) / den;
    if (s <= 0 || t <= 0) return null;
    const p = mix([1, a], [s, u]), q = mix([1, b], [t, v]);
    return { at: mix([0.5, p], [0.5, q]), gap: Math.hypot(p[0] - q[0], p[1] - q[1], p[2] - q[2]), angle: Math.acos(Math.max(-1, Math.min(1, c))) / RAD };
  }

  /** Azimuth and slope of a line between two places, in degrees. */
  const slopeOf = (p, q) => ({ azimuth: wrap(Math.atan2(q[0] - p[0], q[1] - p[1]) / RAD), slope: Math.atan2(q[2] - p[2], Math.hypot(q[0] - p[0], q[1] - p[1])) / RAD });

  // ----------------------------------------------------------------------------------------------------- time

  const SPAN = { Minutes: 6e4, Hours: 36e5, Days: 864e5, Weeks: 6048e5 };

  /** The steps of time the pictures fall in, by the layer's unit: `{ from, to, count }`, newest first. */
  function periods(cameras, unitName) {
    const seen = new Map();
    for (const cam of cameras) {
      const raw = field(cam.attributes, "acquisitionDate"), t = typeof raw === "number" ? raw : raw ? Date.parse(raw) : NaN;
      if (!Number.isFinite(t)) continue;
      const d = new Date(t), y = d.getUTCFullYear(), m = d.getUTCMonth();
      const [from, to] = unitName === "Years" ? [Date.UTC(y, 0), Date.UTC(y + 1, 0)] : unitName === "Months" ? [Date.UTC(y, m), Date.UTC(y, m + 1)]
        : (span => [Math.floor(t / span) * span, (Math.floor(t / span) + 1) * span])(SPAN[unitName] || SPAN.Days);
      const one = seen.get(from) || { from, to, count: 0 };
      one.count += 1;
      seen.set(from, one);
    }
    return [...seen.values()].sort((a, b) => b.from - a.from);
  }

  const inPeriod = (cam, p) => { const raw = field(cam.attributes, "acquisitionDate"), t = typeof raw === "number" ? raw : raw ? Date.parse(raw) : NaN; return !p || (t >= p.from && t < p.to); };

  const api = { DEFAULTS, saidOf, kindOf, isVideo, field, camera, build, sized, axes, anglesOf, toImage, toGround, toDepth, depthAt, ray, toMap, toFrame, heightAt, footprint, within, showing,
    compass, neighbours, sequence, lengthOf, areaOf, accuracyOf, uncertainty, meet, slopeOf, periods, inPeriod, wrap, apart };
  root.GraticulaOriented = api;
  if (typeof module !== "undefined" && module.exports) module.exports = api;
})(typeof window !== "undefined" ? window : globalThis);
