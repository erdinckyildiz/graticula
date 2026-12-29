"use strict";
// ADR-374: where a photograph looks, what ground it shows, and what is measured in it.
const test = require("node:test");
const assert = require("node:assert");
const O = require("../../src/Graticula.Host/wwwroot/oriented-core.js");

const near = (a, b, by = 1e-6, why = "") => assert.ok(Math.abs(a - b) <= by, `${why} ${a} is not ${b}`);
const each = (a, b, by = 1e-6) => a.forEach((v, i) => near(v, b[i], by, `[${i}]`));
const HERE = { x: 3200000, y: 5000000 };
const cam = (attributes, properties = { orientedImageryType: "Horizontal" }, at = HERE, w = 4000, h = 3000) => O.sized(O.camera(attributes, properties, at), w, h);

test("heading is clockwise from north and pitch rises from straight down to the horizon", () => {
  each(O.axes(0, 0, 0).d, [0, 0, -1]);
  each(O.axes(0, 0, 0).u, [0, 1, 0]);
  each(O.axes(90, 90, 0).d, [1, 0, 0]);
  each(O.axes(90, 90, 0).r, [0, -1, 0]);
  // Turned a quarter clockwise, the camera's right points down.
  each(O.axes(0, 90, 90).r, [0, 0, -1]);
});

test("a feature's field is stronger than the layer's property, whatever the case and underscores of its name", () => {
  const c = cam({ camera_heading: 30, CAMERAPITCH: 80, objectid: 4 }, { orientedImageryType: "Horizontal", cameraHeading: 200, cameraPitch: 10, farDistance: 70 });
  assert.deepStrictEqual([c.heading, c.pitch, c.far, c.id, c.unknown], [30, 80, 70, 4, false]);
  assert.strictEqual(cam({ CameraHeading: -999 }).unknown, true);
  assert.strictEqual(cam({}).unknown, true);
  assert.strictEqual(O.camera({}, { orientedImageryType: "Horizontal", elevationSource: { constantElevation: 100 } }, { ...HERE, z: 112 }).height, 12);
});

test("Omega, Phi and Kappa, and the matrix of them, are the same camera as its heading, pitch and roll", () => {
  // Straight down, turned 90 degrees against the clock: the top of the picture is west.
  const down = O.camera({ omega: 0, phi: 0, kappa: 90 }, {}, HERE);
  near(down.pitch, 0); near(down.heading, 270);
  each(down.u, [-1, 0, 0]);
  const want = O.axes(120, 60, 7), m = [want.r, want.u, want.d.map(v => -v)];
  const c = O.camera({ matrix: [0, 1, 2].flatMap(i => m.map(v => v[i])).join(";") }, {}, HERE);
  near(c.heading, 120); near(c.pitch, 60); near(c.roll, 7);
  each(c.d, want.d);
});

test("a pixel's ground is drawn back at that pixel, in a frame, a rolled frame, a surveyed lens and a round picture", () => {
  for (const c of [cam({ cameraHeading: 40, cameraPitch: 45, cameraHeight: 100 }), cam({ cameraHeading: 200, cameraPitch: 60, cameraRoll: 12, cameraHeight: 30 }),
    cam({ cameraHeading: 10, cameraPitch: 20, cameraHeight: 500, focalLength: 5000, a0: 1999.5, a1: 1, a2: 0, b0: 1499.5, b1: 0, b2: -1, principalX: 12, principalY: -8, radial: "1e-9;0;0", tangential: "1e-7;-2e-7" }),
    cam({ cameraHeading: 300, cameraHeight: 2 }, { orientedImageryType: "360" }, HERE, 6000, 3000)]) {
    const p = O.toGround(c, 1500, 2600);
    assert.ok(p, "it shows ground");
    near(p[2], 0, 1e-6);
    const back = O.toImage(c, p);
    near(back.x, 1500, 1e-3); near(back.y, 2600, 1e-3);
  }
});

test("the middle of a level picture is the horizon, and what is behind the camera is not in it", () => {
  const c = cam({ cameraHeading: 0, cameraHeight: 2 });
  assert.strictEqual(O.toGround(c, 2000, 1500), null);
  assert.strictEqual(O.toImage(c, [0, -10, 0]), null);
  near(O.toImage(c, [0, 10, 2]).x, 2000);
});

test("ground that rises is met sooner than level ground", () => {
  const c = cam({ cameraHeading: 0, cameraPitch: 45, cameraHeight: 100 });
  near(O.toGround(c, 2000, 1500)[1], 100, 1e-6);
  const p = O.toGround(c, 2000, 1500, (x, y) => y / 2);
  near(p[1], 200 / 3, 0.01); near(p[2], 100 / 3, 0.01);
});

test("the footprint is the ground in the picture, as far as the far distance and no farther", () => {
  const c = cam({ cameraHeading: 90, cameraHeight: 2, horizontalFieldOfView: 60, farDistance: 40 });
  const ring = O.footprint(c), at = (east, north) => O.within(ring, ...O.toMap(c, [east, north]));
  assert.deepStrictEqual([at(20, 0), at(45, 0), at(-10, 0), at(20, 20), at(1, 0)], [true, false, false, false, false]);
  const wider = O.footprint({ ...c, cover: 50 });
  assert.ok(O.within(wider, ...O.toMap(c, [45, 0])));
  const round = O.footprint(cam({ cameraHeading: 0 }, { orientedImageryType: "360", farDistance: 30 }));
  assert.ok(O.within(round, ...O.toMap(c, [0, -29])) && !O.within(round, ...O.toMap(c, [0, -31])));
});

test("the best picture of a place is near and has it toward the middle; one with no heading comes last", () => {
  const east = metres => ({ x: HERE.x + metres / O.camera({}, {}, HERE).k, y: HERE.y });
  const all = [cam({ objectid: 1, cameraHeading: 90 }), cam({ objectid: 2, cameraHeading: 65 }), cam({ objectid: 3, cameraHeading: 270 }), cam({ objectid: 4 })];
  const found = O.showing(all, ...Object.values(east(20)));
  assert.deepStrictEqual(found.map(f => f.cam.id), [1, 2, 4]);
  near(found[0].away, 20, 1e-6); near(found[0].bearing, 270);
  assert.strictEqual(O.compass(found)[0].quarter, 3);
  assert.deepStrictEqual(O.showing(all, ...Object.values(east(20)), { maximumDistance: 10 }), []);
});

test("the next picture each way, and only those that look the same way when that is asked", () => {
  const k = O.camera({}, {}, HERE).k, put = (id, e, n, heading) => cam({ objectid: id, cameraHeading: heading }, undefined, { x: HERE.x + e / k, y: HERE.y + n / k });
  const all = [put(1, 0, 0, 0), put(2, 0, 10, 180), put(3, 0, 20, 0), put(4, 10, 1, 0)];
  assert.deepStrictEqual(O.neighbours(all, all[0], 0).map(n => n && n.cam.id), [2, 4, null, null]);
  assert.deepStrictEqual(O.neighbours(all, all[0], 0, { heading: true }).map(n => n && n.cam.id), [3, 4, null, null]);
  assert.deepStrictEqual(O.neighbours(all, all[0], 90).map(n => n && n.cam.id), [4, null, null, 2]);
});

test("pictures follow each other by the layer's fields, then by date, and those without one come last", () => {
  const c = (objectid, line, frame, when) => ({ id: objectid, attributes: { objectid, line, frame, acquisition_date: when } });
  const all = [c(1, "B", 1, 5), c(2, "A", 10, null), c(3, "A", 9, 3)];
  assert.deepStrictEqual(O.sequence(all, { sequenceOrderFields: [{ field: "line", order: "asc" }, { field: "frame", order: "desc" }] }).map(o => o.id), [2, 3, 1]);
  assert.deepStrictEqual(O.sequence(all).map(o => o.id), [3, 1, 2]);
});

test("a height is read up from its foot, and a deviation of the camera is carried into it", () => {
  const c = cam({ cameraHeading: 0, cameraHeight: 2 }), foot = [1, 10, 0], top = O.toImage(c, [1, 10, 6]);
  near(O.heightAt(c, foot, top.x, top.y), 6, 1e-6);
  const low = O.toImage(c, foot);
  const measure = m => { const f = O.toGround(m, low.x, low.y); return f && O.heightAt(m, f, top.x, top.y); };
  assert.ok(O.uncertainty(c, [0, 0.1], measure) > 0.2);
  assert.strictEqual(O.accuracyOf({}, { orientationAccuracy: "0;0" }), null);
  assert.deepStrictEqual(O.accuracyOf({ OrientationAccuracy: "10;20" }, {}), [10, 20]);
});

test("two pictures of one thing place it", () => {
  const one = cam({ cameraHeading: 45, cameraHeight: 2 }), k = one.k;
  const two = cam({ cameraHeading: 315, cameraHeight: 3 }, undefined, { x: HERE.x + 20 / k, y: HERE.y });
  const a = O.toImage(one, [10, 11, 5]), b = O.toImage(two, [-10, 11, 5]);
  const found = O.meet(one, a.x, a.y, two, b.x, b.y);
  each(found.at, [10, 11, 5], 1e-5); near(found.gap, 0, 1e-5);
  assert.strictEqual(O.meet(one, a.x, a.y, one, a.x, a.y), null);
  near(O.slopeOf([0, 0, 0], [10, 0, 10]).slope, 45); near(O.slopeOf([0, 0, 0], [10, 0, 10]).azimuth, 90);
});

test("the layer's unit of time gathers its pictures", () => {
  const c = t => ({ attributes: { AcquisitionDate: t } });
  const all = [c(Date.UTC(2026, 0, 5)), c(Date.UTC(2026, 0, 25)), c("2026-02-01T00:00:00Z"), c(null)];
  assert.deepStrictEqual(O.periods(all, "Months").map(p => p.count), [1, 2]);
  assert.strictEqual(O.inPeriod(all[0], O.periods(all, "Months")[1]), true);
});

test("a coarse depth picture is read between its pixels on the ground and not across an edge", () => {
  // A level ground seen from 2 m: the distance along the ray at a row is 2 / sin(its angle down).
  const w = 8, h = 40, down = v => 0.05 + 0.3 * v, d = { w, h, data: new Float32Array(w * h) };
  for (let j = 0; j < h; j++) for (let i = 0; i < w; i++) d.data[j * w + i] = 2 / Math.sin(down((j + 0.5) / h));
  for (const v of [0.05, 0.3, 0.512, 0.9]) near(O.depthAt(d, 0.4, v), 2 / Math.sin(down(v)), 0.02);
  d.data[20 * w + 3] = 1;
  near(O.depthAt(d, 3.5 / w, 20.5 / h), 1);
  assert.ok(O.depthAt(d, 4.4 / w, 20.5 / h) > 5);
  d.data[20 * w + 3] = NaN;
  assert.strictEqual(O.depthAt(d, 3.5 / w, 20.5 / h), null);
});

test("what a layer says itself is told from what its document fills in", () => {
  const said = O.saidOf({ orientedImageryInfo: { assumed: ["cameraHeight"], orientedImageryProperties: { orientedImageryType: "360", cameraHeight: 1.8 } } });
  assert.deepStrictEqual(said, { orientedImageryType: "360" });
  assert.deepStrictEqual(O.saidOf({ orientedImageryInfo: { orientedImageryProperties: { cameraHeight: 2 } } }), { cameraHeight: 2 });
  assert.strictEqual(O.saidOf({}), null);
  assert.strictEqual(O.saidOf(null), null);
});
