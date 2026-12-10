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
