// ADR-374: what Studio reads in a photograph, and the features and properties it makes of it. The files are built here,
// byte by byte, from the published layouts: Exif (CIPA DC-008), Photo Sphere XMP and DJI's XMP names.
const test = require("node:test");
const assert = require("node:assert");
const { oistRead, oistKind, oistFeature, oistProperties } = require("../../src/Graticula.Host/wwwroot/oriented-studio.js");

const segment = (marker, body) => Buffer.concat([Buffer.from([0xff, marker, (body.length + 2) >> 8, (body.length + 2) & 255]), body]);
const TYPE = { ascii: 2, short: 3, long: 4, rational: 5 };

/** A TIFF block of [tag, type, values] lists: the first directory, its Exif directory and its GPS directory. */
function exif({ first = [], taken = [], gps = [] }, little) {
  const u16 = n => { const b = Buffer.alloc(2); if (little) b.writeUInt16LE(n); else b.writeUInt16BE(n); return b; };
  const u32 = n => { const b = Buffer.alloc(4); if (little) b.writeUInt32LE(n); else b.writeUInt32BE(n); return b; };
  const bytes = (type, v) => type === "ascii" ? Buffer.from(`${v}\0`, "latin1") : Buffer.concat(v.map(n => type === "short" ? u16(n) : type === "long" ? u32(n) : Buffer.concat([u32(n[0]), u32(n[1])])));
  const lay = (entries, at) => {
    let data = Buffer.alloc(0); const from = at + 2 + 12 * entries.length + 4;
    const rows = entries.map(([tag, type, v]) => {
      const b = bytes(type, v), n = type === "ascii" ? b.length : v.length;
      let slot;
      if (b.length <= 4) slot = Buffer.concat([b, Buffer.alloc(4 - b.length)]); else { slot = u32(from + data.length); data = Buffer.concat([data, b, Buffer.alloc(b.length % 2)]); }
      return Buffer.concat([u16(tag), u16(TYPE[type]), u32(n), slot]);
    });
    return Buffer.concat([u16(entries.length), ...rows, u32(0), data]);
  };
  const size = lay([...first, [0x8769, "long", [0]], [0x8825, "long", [0]]], 8).length;
  const second = lay(taken, 8 + size), third = lay(gps, 8 + size + second.length);
  const root = lay([...first, [0x8769, "long", [8 + size]], [0x8825, "long", [8 + size + second.length]]], 8);
  return Buffer.concat([Buffer.from(little ? "II" : "MM"), u16(42), u32(8), root, second, third]);
}

function jpeg({ tiff, xmp, w = 4000, h = 3000 }) {
  const parts = [Buffer.from([0xff, 0xd8])];
  if (tiff) parts.push(segment(0xe1, Buffer.concat([Buffer.from("Exif\0\0", "latin1"), tiff])));
  if (xmp) parts.push(segment(0xe1, Buffer.from(`http://ns.adobe.com/xap/1.0/\0${xmp}`, "latin1")));
  parts.push(segment(0xc0, Buffer.from([8, h >> 8, h & 255, w >> 8, w & 255, 3])), Buffer.from([0xff, 0xda, 0, 2]));
  const all = Buffer.concat(parts);
  return all.buffer.slice(all.byteOffset, all.byteOffset + all.length);
}

const place = (south, west) => [[1, "ascii", south ? "S" : "N"], [2, "rational", [[41, 1], [30, 1], [36, 1]]], [3, "ascii", west ? "W" : "E"], [4, "rational", [[29, 1], [0, 1], [18, 1]]]];

for (const little of [true, false]) test(`a phone's photograph says where, which way, how wide and when (${little ? "little" : "big"} endian)`, () => {
  const p = oistRead(jpeg({ tiff: exif({ taken: [[0x9003, "ascii", "2026:03:01 10:00:00"], [0x9011, "ascii", "+03:00"], [0xa405, "short", [26]]], gps: [...place(true, true), [16, "ascii", "T"], [17, "rational", [[4550, 100]]]] }, little) }));
  assert.ok(Math.abs(p.lat + 41.51) < 1e-9 && Math.abs(p.lon + 29.005) < 1e-9);
  assert.strictEqual(p.heading, 45.5);
  assert.strictEqual(p.magnetic, false);
  assert.strictEqual(p.taken, Date.parse("2026-03-01T07:00:00Z"));
  // 26 mm on a 43.27 mm diagonal, four by three: 67.4 degrees across.
  assert.ok(Math.abs(p.hfov - 67.4) < 0.1, String(p.hfov));
  assert.strictEqual(p.kind, "Horizontal");
});

test("a photograph held upright is as narrow as it is shown", () => {
  const p = oistRead(jpeg({ tiff: exif({ first: [[0x0112, "short", [6]]], taken: [[0xa405, "short", [26]]], gps: place() }, true) }));
  assert.deepStrictEqual([p.w, p.h], [3000, 4000]);
  assert.ok(p.hfov < 54, String(p.hfov));
});

test("a drone's gimbal and height are read, and what is tilted says its kind", () => {
  const dji = (pitch, element) => element
    ? `<drone-dji:GimbalPitchDegree>${pitch}</drone-dji:GimbalPitchDegree><drone-dji:GimbalYawDegree>-90.0</drone-dji:GimbalYawDegree><drone-dji:RelativeAltitude>+60.50</drone-dji:RelativeAltitude>`
    : `<x drone-dji:GimbalPitchDegree="${pitch}" drone-dji:GimbalYawDegree="-90.0" drone-dji:RelativeAltitude="+60.50"/>`;
  for (const element of [false, true]) {
    const p = oistRead(jpeg({ tiff: exif({ gps: place() }, true), xmp: dji("-90.00", element) }));
    assert.deepStrictEqual([p.pitch, p.heading, p.height, p.kind], [0, 270, 60.5, "Nadir"]);
  }
  assert.strictEqual(oistRead(jpeg({ tiff: exif({ gps: place() }, true), xmp: dji("-45") })).kind, "Oblique");
});

test("a photo sphere is a 360 degree picture turned as its own heading says", () => {
  const p = oistRead(jpeg({ tiff: exif({ taken: [[0xa405, "short", [15]]], gps: [...place(), [16, "ascii", "M"], [17, "rational", [[10, 1]]]] }, true), xmp: '<x GPano:ProjectionType="equirectangular" GPano:PoseHeadingDegrees="123.5"/>' }));
  assert.deepStrictEqual([p.kind, p.heading, p.magnetic, p.hfov], ["360", 123.5, false, null]);
});

test("what a file does not say is null, and a broken or foreign file says nothing", () => {
  const none = oistRead(jpeg({}));
  assert.deepStrictEqual([none.lat, none.lon, none.heading, none.pitch, none.height, none.taken, none.hfov], [null, null, null, null, null, null, null]);
  assert.strictEqual(oistRead(Buffer.from("not a picture at all").buffer).lat, null);
  const whole = jpeg({ tiff: exif({ gps: place() }, true) });
  for (let n = 0; n < whole.byteLength; n++) oistRead(whole.slice(0, n));
  // A camera without a fix writes zero and zero, and that place is in the sea off Africa.
  assert.strictEqual(oistRead(jpeg({ tiff: exif({ gps: [[1, "ascii", "N"], [2, "rational", [[0, 1], [0, 1], [0, 1]]], [3, "ascii", "E"], [4, "rational", [[0, 1], [0, 1], [0, 1]]]] }, true) })).lat, null);
});

test("a feature holds what its photograph said and nothing for the rest", () => {
  const flat = { name: "a.jpg", kind: "Horizontal", lon: 29, lat: 41, heading: 0, pitch: null, roll: null, height: null, hfov: 60.12345678, taken: 5 };
  assert.deepStrictEqual(oistFeature(flat, 0, "Horizontal"), { geometry: { x: 29, y: 41, spatialReference: { wkid: 4326 } }, attributes: { name: "a.jpg", sequenceorder: 1, acquisitiondate: 5, cameraheading: 0, horizontalfieldofview: 60.123457 } });
  assert.strictEqual(oistFeature({ ...flat, kind: "360" }, 0, "Horizontal").attributes.orientedimagerytype, "360");
  assert.strictEqual(oistKind([{ kind: "360" }, { kind: "Horizontal" }, { kind: "360" }]), "360");
  assert.strictEqual(oistKind([]), "Horizontal");
});

test("an emptied box takes its property away and an unasked one stays", () => {
  assert.deepStrictEqual(oistProperties({ farDistance: 50, imagePathPrefix: "x", other: 1 }, { farDistance: "", nearDistance: 0, imagePathPrefix: "y" }), { imagePathPrefix: "y", other: 1, nearDistance: 0 });
});

test("the field the pictures are ordered by takes the newer list's place only when it is changed", () => {
  const { oistOrder } = require("../../src/Graticula.Host/wwwroot/oriented-studio.js");
  const had = { sequenceOrderFields: [{ field: "seq", order: "asc" }, { field: "taken" }], farDistance: 40 };
  assert.strictEqual(oistOrder(had), "seq");
  assert.deepStrictEqual(oistProperties(had, { sequenceOrderField: "seq" }), had);
  assert.deepStrictEqual(oistProperties(had, { sequenceOrderField: "name" }), { farDistance: 40, sequenceOrderField: "name" });
  assert.deepStrictEqual(oistProperties(had, { sequenceOrderField: "" }), { farDistance: 40 });
});
