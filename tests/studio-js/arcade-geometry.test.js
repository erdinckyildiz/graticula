// The geometry functions added to Studio's Arcade on 2026-12-10 (D-476, second pass): the constructors, Extent,
// EnvelopeIntersects, RingIsClockwise, Centroid, Angle, Bearing and the geodetic measures. The expected geodetic values
// were measured with GeographicLib 2.x (Geodesic.WGS84, Inverse and Polygon) on 2026-12-10, outside this repository;
// the Flinders Peak to Buninyong distance is Vincenty's own 1975 example.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const W = path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot");
const A = require(path.join(W, "arcade.js"));
const run = (source, profile = {}) => A.evaluate(source, profile, { zone: "UTC" });
const close = (actual, expected, relative, what) =>
  assert.ok(Math.abs(actual - expected) <= Math.abs(expected) * relative, `${what}: ${actual} is not within ${relative} of ${expected}`);
const geo = "spatialReference: {wkid: 4326}";

test("Point, Polygon, Polyline, Multipoint and Extent make geometries from a dictionary or JSON text", () => {
  assert.equal(run("TypeOf(Point({x: 1, y: 2}))"), "Point");
  assert.equal(run("Point('{\"x\": 3, \"y\": 4}').y"), 4);
  assert.equal(run("TypeOf(Polygon({rings: [[[0,0],[0,1],[1,1],[0,0]]]}))"), "Polygon");
  assert.equal(run("TypeOf(Polyline({paths: [[[0,0],[1,1]]]}))"), "Polyline");
  assert.equal(run("TypeOf(Multipoint({points: [[0,0],[1,1]]}))"), "Multipoint");
  assert.equal(run("Extent({xmin: 0, ymin: 1, xmax: 2, ymax: 3}).xmax"), 2);
  assert.throws(() => run("Point({paths: [[[0,0],[1,1]]]})"), /describes a Polyline, not a Point/);
  assert.throws(() => run("Point('not json')"), /not a geometry's JSON/);
});

test("Extent of a geometry, EnvelopeIntersects and RingIsClockwise", () => {
  assert.equal(run("var e = Extent(Polyline({paths: [[[0,5],[3,-4],[1,1]]], spatialReference: {wkid: 3857}})); [e.xmin, e.ymin, e.xmax, e.ymax]").join(), "0,-4,3,5");
  assert.equal(run("Extent(Polyline({paths: [[[0,5],[3,-4]]], spatialReference: {wkid: 3857}})).spatialReference.wkid"), 3857);
  // Two L-shaped lines whose boxes meet though the lines do not.
  assert.equal(run("EnvelopeIntersects(Polyline({paths: [[[0,0],[10,0],[10,10]]]}), Polyline({paths: [[[1,9],[1,1]]]}))"), true);
  assert.equal(run("Intersects(Polyline({paths: [[[0,0],[10,0],[10,10]]]}), Polyline({paths: [[[1,9],[1,1]]]}))"), false);
  assert.equal(run("EnvelopeIntersects(Point({x: 0, y: 0}), Point({x: 1, y: 1}))"), false);
  assert.equal(run("RingIsClockwise([[0,0],[0,1],[1,1],[1,0]])"), true);
  assert.equal(run("RingIsClockwise([Point({x:0,y:0}), Point({x:1,y:0}), Point({x:1,y:1}), Point({x:0,y:1})])"), false);
});

test("Centroid is the centre of area with holes taken away, or the points' mean; labelPoint is refused", () => {
  assert.equal(run("var c = Centroid(Polygon({rings: [[[0,0],[0,10],[10,10],[10,0],[0,0]]]})); [c.x, c.y]").join(), "5,5");
  // A 10 by 10 square with a 5 by 10 hole on its right half: the centre moves to the left half's.
  assert.equal(run("var c = Centroid(Polygon({rings: [[[0,0],[0,10],[10,10],[10,0],[0,0]], [[5,0],[10,0],[10,10],[5,10],[5,0]]]})); [c.x, c.y]").join(), "2.5,5");
  assert.equal(run("var c = Centroid([Point({x:0,y:0}), Point({x:2,y:4})]); [c.x, c.y]").join(), "1,2");
  assert.throws(() => run("Centroid(Polygon({rings: [[[0,0],[0,1],[1,1],[0,0]]]}), 'labelPoint')"), /only 'geometric'/);
});

test("Angle is counter-clockwise from east, Bearing clockwise from north", () => {
  assert.equal(run("Angle(Point({x:0,y:0}), Point({x:0,y:1}))"), 90);
  assert.equal(run("Angle(Point({x:0,y:0}), Point({x:-1,y:0}))"), 180);
  assert.equal(run("Bearing(Point({x:0,y:0}), Point({x:1,y:0}))"), 90);
  assert.equal(run("Bearing(Point({x:0,y:0}), Point({x:0,y:-1}))"), 180);
  // Around the middle point, from the first to the third.
  assert.equal(run("Angle(Point({x:1,y:0}), Point({x:0,y:0}), Point({x:0,y:1}))"), 90);
  assert.equal(run("Bearing(Point({x:0,y:1}), Point({x:0,y:0}), Point({x:1,y:0}))"), 90);
  assert.throws(() => run("Angle(Polyline({paths: [[[0,0],[1,1]]]}), Point({x:0,y:1}))"), /takes points/);
});

test("the geodetic measures agree with GeographicLib on the WGS 84 ellipsoid", () => {
  close(run(`DistanceGeodetic(Point({x: 144.42486789, y: -37.95103342, ${geo}}), Point({x: 143.92649554, y: -37.65282114, ${geo}}))`), 54972.2705054, 1e-9, "Flinders Peak to Buninyong");
  close(run(`DistanceGeodetic(Point({x: 29, y: 41, ${geo}}), Point({x: 29.4, y: 41.3, ${geo}}), 'kilometers')`), 47.30194727740, 1e-9, "Istanbul, kilometres");
  close(run(`AreaGeodetic(Polygon({rings: [[[0,0],[0,1],[1,1],[1,0],[0,0]]], ${geo}}))`), 12308778361.469, 1e-6, "a degree square on the equator");
  close(run(`AreaGeodetic(Polygon({rings: [[[29,41],[29,41.01],[29.01,41.01],[29.01,41],[29,41]]], ${geo}}), 'hectares')`), 93.42843086, 1e-8, "a small square at 41°N");
  close(run(`AreaGeodetic(Polygon({rings: [[[10,60],[10,60.5],[11,60.5],[11,60],[10,60]]], ${geo}}))`), 3084929054.2946, 1e-6, "half a degree at 60°N");
  close(run(`LengthGeodetic(Polyline({paths: [[[0,0],[1,0]]], ${geo}}))`), 111319.49079, 1e-9, "a degree of the equator");
});

test("a Web Mercator geometry is measured on the ground, where the planar measure overstates it", () => {
  // A 1 km square in Web Mercator at 60°N is about 500 m a side on the ground: a quarter of the area.
  const y = 8399737.89; // 60°N in Web Mercator
  const square = `Polygon({rings: [[[0,${y}],[0,${y + 1000}],[1000,${y + 1000}],[1000,${y}],[0,${y}]]], spatialReference: {wkid: 102100, latestWkid: 3857}})`;
  assert.equal(Math.round(run(`Area(${square})`)), 1000000);
  close(run(`AreaGeodetic(${square})`), 250000, 0.01, "the ground area of a Mercator kilometre square at 60°N");
  close(run(`LengthGeodetic(Polyline({paths: [[[0,0],[111319.49079,0]]], spatialReference: {wkid: 3857}}))`), 111319.49079, 1e-8, "a degree of the equator from Mercator");
});

test("a projected spatial reference other than Web Mercator, and a curve type other than geodesic, are refused by name", () => {
  assert.throws(() => run("AreaGeodetic(Polygon({rings: [[[0,0],[0,1],[1,1],[0,0]]], spatialReference: {wkid: 32635}}))"), /32635/);
  assert.throws(() => run(`LengthGeodetic(Polyline({paths: [[[0,0],[1,0]]], ${geo}}), 'meters', 'loxodrome')`), /geodesic curve type only/);
  assert.throws(() => run(`DistanceGeodetic(Polyline({paths: [[[0,0],[1,0]]], ${geo}}), Point({x: 0, y: 0, ${geo}}))`), /two points/);
  assert.equal(A.status("AreaGeodetic"), "built");
  assert.equal(A.status("Intersection"), "refused");
});

// ---- 2026-12-11 (D-476, third pass): the operations that need no polygon overlay and the measures along a line.

const json = source => JSON.parse(run(`Text(${source})`));
const square = "Polygon({rings: [[[0,0],[0,4],[4,4],[4,0],[0,0]]], spatialReference: {wkid: 3857}})";

test("Rotate turns a geometry counter-clockwise about a point, or about its centroid", () => {
  assert.deepEqual(run("var g = Rotate(Point({x: 1, y: 0}), 90, Point({x: 0, y: 0})); [Round(g.x, 9), Round(g.y, 9)]"), [0, 1]);
  const turned = json(`Rotate(${square}, 90)`);
  assert.deepEqual(turned.rings[0].map(([x, y]) => [Math.round(x * 1e9) / 1e9 + 0, Math.round(y * 1e9) / 1e9 + 0]), [[4, 0], [0, 0], [0, 4], [4, 4], [4, 0]]);
  assert.equal(turned.spatialReference.wkid, 3857);
  assert.equal(run("TypeOf(Rotate(Extent({xmin: 0, ymin: 0, xmax: 2, ymax: 1}), 45))"), "Polygon");
  assert.equal(run("Rotate(null, 10)"), null);
});

test("Generalize keeps the vertices that deviate more than the tolerance; Densify adds vertices no farther apart than the length", () => {
  assert.deepEqual(json("Generalize(Polyline({paths: [[[0,0],[1,0.1],[2,0],[3,5],[4,0]]]}), 0.5)").paths, [[[0, 0], [2, 0], [3, 5], [4, 0]]]);
  assert.deepEqual(json("Generalize(Polyline({paths: [[[0,0],[1,0.1],[2,0]]]}), 0.5)").paths, [[[0, 0], [2, 0]]]);
  // A ring that would fall below three vertices is kept, or dropped when degenerate parts are removed.
  const thin = "Polygon({rings: [[[0,0],[0,0.1],[10,0.1],[10,0],[0,0]]]})";
  assert.equal(json(`Generalize(${thin}, 1)`).rings.length, 1);
  assert.equal(json(`Generalize(${thin}, 1, true)`).rings.length, 0);
  assert.equal(run("Area(Generalize(" + square + ", 0.1))"), 16);
  const dense = json("Densify(Polyline({paths: [[[0,0],[10,0]]]}), 3)").paths[0];
  assert.deepEqual(dense.map(p => p[0]), [0, 2.5, 5, 7.5, 10]);
  assert.equal(json(`Densify(${square}, 1)`).rings[0].length, 17);
  assert.throws(() => run("Densify(Polyline({paths: [[[0,0],[1,0]]]}), 0)"), /more than zero/);
  assert.equal(run("Length(Densify(Polyline({paths: [[[0,0],[3,4]]], spatialReference: {wkid: 3857}}), 1, 'meters'))"), 5);
});

test("ConvexHull is a clockwise ring round the points, a line when they are collinear and a point when there is one", () => {
  const hull = json("ConvexHull(Multipoint({points: [[0,0],[2,0],[1,1],[2,2],[0,2],[1,0]]}))");
  assert.equal(hull.rings[0].length, 5);
  assert.equal(run("RingIsClockwise(ConvexHull(Multipoint({points: [[0,0],[2,0],[1,1],[2,2],[0,2]]})).rings[0])"), true);
  assert.equal(run("Area(ConvexHull(Polyline({paths: [[[0,0],[4,0],[4,3]]]})))"), 6);
  assert.equal(run("TypeOf(ConvexHull(Multipoint({points: [[0,0],[1,1],[2,2]]})))"), "Polyline");
  assert.equal(run("TypeOf(ConvexHull(Multipoint({points: [[3,3],[3,3]]})))"), "Point");
});

test("Clip cuts a polygon, a line, points and an extent by an envelope", () => {
  const box = "Extent({xmin: 1, ymin: 1, xmax: 3, ymax: 5})";
  assert.equal(run(`Area(Clip(${square}, ${box}))`), 6);
  assert.equal(run(`RingIsClockwise(Clip(${square}, ${box}).rings[0])`), true);
  // A concave U whose two arms the box cuts apart: the area is exact.
  const u = "Polygon({rings: [[[0,0],[0,4],[1,4],[1,1],[3,1],[3,4],[4,4],[4,0],[0,0]]]})";
  assert.equal(run(`Area(Clip(${u}, Extent({xmin: 0, ymin: 2, xmax: 4, ymax: 4})))`), 4);
  assert.deepEqual(json("Clip(Polyline({paths: [[[0,0],[4,4],[8,0]]]}), Extent({xmin: 1, ymin: 0, xmax: 7, ymax: 3}))").paths,
    [[[1, 1], [3, 3]], [[5, 3], [7, 1]]]);
  assert.deepEqual(json("Clip(Multipoint({points: [[0,0],[2,2],[9,9]]}), Extent({xmin: 1, ymin: 1, xmax: 3, ymax: 3}))").points, [[2, 2]]);
  assert.equal(run("Clip(Point({x: 9, y: 9}), Extent({xmin: 0, ymin: 0, xmax: 1, ymax: 1}))"), null);
  assert.deepEqual(json("Clip(Extent({xmin: 0, ymin: 0, xmax: 4, ymax: 4}), Extent({xmin: 2, ymin: 1, xmax: 9, ymax: 3}))"), { xmin: 2, ymin: 1, xmax: 4, ymax: 3 });
  assert.equal(run(`Clip(${square}, Extent({xmin: 10, ymin: 10, xmax: 11, ymax: 11}))`), null);
  assert.throws(() => run(`Clip(${square}, Point({x: 1, y: 1}))`), /takes an Extent/);
});

test("NearestCoordinate and NearestVertex answer the point, its distance and the side of the line", () => {
  const line = "Polyline({paths: [[[0,0],[10,0]]]})";
  assert.deepEqual(json(`NearestCoordinate(${line}, Point({x: 3, y: 2}))`), { coordinate: { x: 3, y: 0 }, distance: 2, sideOfLine: "left" });
  assert.equal(run(`NearestCoordinate(${line}, Point({x: 3, y: -2})).sideOfLine`), "right");
  assert.equal(run(`NearestCoordinate(${line}, Point({x: 3, y: 0})).sideOfLine`), "straddle");
  assert.deepEqual(json(`NearestVertex(${line}, Point({x: 3, y: 4}))`), { coordinate: { x: 0, y: 0 }, distance: 5, sideOfLine: "left" });
  // Inside a clockwise outer ring, the interior is on the right of each edge.
  assert.equal(run("NearestCoordinate(Polygon({rings: [[[0,0],[0,10],[10,10],[10,0],[0,0]]]}), Point({x: 1, y: 5})).sideOfLine"), "right");
  assert.equal(run("NearestVertex(Multipoint({points: [[0,0],[5,5]]}), Point({x: 4, y: 4})).coordinate.x"), 5);
});

test("PointToCoordinate, DistanceToCoordinate and MeasureToCoordinate walk a line, the gaps between its paths not counted", () => {
  const two = "Polyline({paths: [[[0,0],[10,0]], [[20,0],[20,10]]]})";
  assert.deepEqual(json(`PointToCoordinate(${two}, Point({x: 21, y: 4}))`),
    { coordinate: { x: 20, y: 4 }, distance: 1, distanceAlong: 14, partId: 1, segmentId: 0 });
  assert.deepEqual(json(`DistanceToCoordinate(${two}, 14)`), { coordinate: { x: 20, y: 4 }, partId: 1, segmentId: 0 });
  // At a vertex, the segment that ends there; at the first vertex, 0.
  assert.equal(run("DistanceToCoordinate(Polyline({paths: [[[0,0],[5,0],[5,5]]]}), 5).segmentId"), 0);
  assert.equal(run("DistanceToCoordinate(Polyline({paths: [[[0,0],[5,0],[5,5]]]}), 6).segmentId"), 1);
  assert.equal(run("DistanceToCoordinate(Polyline({paths: [[[0,0],[5,0],[5,5]]]}), 0).segmentId"), 0);
  assert.equal(run(`DistanceToCoordinate(${two}, 25)`), null);
  assert.equal(run("DistanceToCoordinate([Point({x: 0, y: 0}), Point({x: 0, y: 8})], 2).coordinate.y"), 2);
  const measured = "Polyline({hasM: true, paths: [[[0,0,0],[10,0,100],[10,10,200]]]})";
  assert.deepEqual(json(`MeasureToCoordinate(${measured}, 150)`), { coordinate: { x: 10, y: 5, m: 150 }, distanceAlong: 15, partId: 0, segmentId: 1 });
  assert.equal(run(`MeasureToCoordinate(${measured}, 900)`), null);
  assert.equal(run("MeasureToCoordinate(Polyline({paths: [[[0,0],[10,0]]]}), 5)"), null, "a line without measures has none to find");
  assert.throws(() => run(`PointToCoordinate(${square}, Point({x: 0, y: 0}))`), /takes a polyline; a Polygon was given/);
});

test("the overlay family is still refused by name", () => {
  for (const name of ["Intersection", "Union", "Difference", "Cut", "Offset", "Simplify", "Crosses", "Touches", "Overlaps", "Relate", "BufferGeodetic"]) {
    assert.equal(A.status(name), "refused", name);
  }
  for (const name of ["Rotate", "Generalize", "Densify", "ConvexHull", "Clip", "NearestCoordinate", "NearestVertex", "PointToCoordinate",
    "DistanceToCoordinate", "MeasureToCoordinate"]) assert.equal(A.status(name), "built", name);
});
