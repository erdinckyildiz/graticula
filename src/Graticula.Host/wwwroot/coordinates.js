/*
  A place on the earth written and read in the notations people use: decimal degrees, degrees and minutes, UTM and UPS,
  MGRS and USNG. Moved out of experience-core.js (ADR-361 §5.20) for Scene Viewer's Location tool (ADR-375), so the two
  read and write a place alike. No page in it; it runs, and is tested, in Node. One global, GraticulaCoordinates.
*/
(function (root) {
  "use strict";

  const isObject = v => v !== null && typeof v === "object" && !Array.isArray(v);

  /*
   * Coordinate Conversion (format §5.20). UTM is the transverse Mercator on WGS 84 by Krüger's series to the third
   * order, as Karney (2011, "Transverse Mercator with an accuracy of a few nanometers") sets it out — well under a
   * millimetre within a zone. MGRS and USNG name UTM's 100 km squares by the published lettering (NGA TM 8358.1);
   * the polar caps, north of 84° and south of 80° S, are UPS (§5.35 step 34), lettered by the same standard.
   */
  const UTM = (() => {
    const a = 6378137, f = 1 / 298.257223563, n = f / (2 - f), k0 = 0.9996;
    const A = a / (1 + n) * (1 + n * n / 4 + n ** 4 / 64);
    const alpha = [n / 2 - 2 * n * n / 3 + 5 * n ** 3 / 16, 13 * n * n / 48 - 3 * n ** 3 / 5, 61 * n ** 3 / 240];
    const beta = [n / 2 - 2 * n * n / 3 + 37 * n ** 3 / 96, n * n / 48 + n ** 3 / 15, 17 * n ** 3 / 480];
    const delta = [2 * n - 2 * n * n / 3 - 2 * n ** 3, 7 * n * n / 3 - 8 * n ** 3 / 5, 56 * n ** 3 / 15];
    const e2n = 2 * Math.sqrt(n) / (1 + n);
    return { A, alpha, beta, delta, e2n, k0 };
  })();
  const BANDS = "CDEFGHJKLMNPQRSTUVWX";
  const rad = d => d * Math.PI / 180, deg = r => r * 180 / Math.PI;

  /** The UTM zone of a place, with Norway's and Svalbard's exceptions. */
  function utmZone(lat, lon) {
    const x = ((lon + 180) % 360 + 360) % 360 - 180;
    let z = Math.min(60, Math.floor((x + 180) / 6) + 1);
    if (lat >= 56 && lat < 64 && x >= 3 && x < 12) z = 32;
    if (lat >= 72 && lat < 84 && x >= 0 && x < 42) z = x < 9 ? 31 : x < 21 ? 33 : x < 33 ? 35 : 37;
    return z;
  }

  /** WGS 84 latitude and longitude to UTM in a zone: `{ zone, band, north, easting, northing }`, or null at the poles. */
  function toUtm(lat, lon, zone) {
    if (!Number.isFinite(lat) || !Number.isFinite(lon) || lat < -80 || lat > 84) return null;
    const z = zone || utmZone(lat, lon);
    const lon0 = rad((z - 1) * 6 - 180 + 3);
    const phi = rad(lat), lam = rad(lon) - lon0;
    const t = Math.sinh(Math.atanh(Math.sin(phi)) - UTM.e2n * Math.atanh(UTM.e2n * Math.sin(phi)));
    const xi = Math.atan2(t, Math.cos(lam)), eta = Math.atanh(Math.sin(lam) / Math.sqrt(1 + t * t));
    let e = eta, nn = xi;
    UTM.alpha.forEach((al, i) => { const j = 2 * (i + 1); e += al * Math.cos(j * xi) * Math.sinh(j * eta); nn += al * Math.sin(j * xi) * Math.cosh(j * eta); });
    const north = lat >= 0;
    return { zone: z, band: BANDS[Math.min(19, Math.floor((lat + 80) / 8))], north,
      easting: 500000 + UTM.k0 * UTM.A * e, northing: (north ? 0 : 10000000) + UTM.k0 * UTM.A * nn };
  }

  /** UTM back to WGS 84 `[lat, lon]`. */
  function fromUtm(zone, north, easting, northing) {
    const xi = (northing - (north ? 0 : 10000000)) / (UTM.k0 * UTM.A), eta = (easting - 500000) / (UTM.k0 * UTM.A);
    let x = xi, y = eta;
    UTM.beta.forEach((b, i) => { const j = 2 * (i + 1); x -= b * Math.sin(j * xi) * Math.cosh(j * eta); y -= b * Math.cos(j * xi) * Math.sinh(j * eta); });
    const chi = Math.asin(Math.sin(x) / Math.cosh(y));
    let phi = chi;
    UTM.delta.forEach((d, i) => { phi += d * Math.sin(2 * (i + 1) * chi); });
    const lon = deg(Math.atan2(Math.sinh(y), Math.cos(x))) + (zone - 1) * 6 - 180 + 3;
    return [deg(phi), ((lon + 540) % 360) - 180];
  }

  /** Universal Polar Stereographic on WGS 84 (scale 0.994 at the pole, false origin 2,000 km each way). */
  const UPS = (() => {
    const a = 6378137, f = 1 / 298.257223563, e = Math.sqrt(f * (2 - f));
    return { a, e, k0: 0.994, c: Math.sqrt((1 + e) ** (1 + e) * (1 - e) ** (1 - e)) };
  })();

  /** WGS 84 to UPS: `{ letter, north, easting, northing }` — A or B in the south, Y or Z in the north — or null where UTM is. */
  function toUps(lat, lon) {
    if (!Number.isFinite(lat) || !Number.isFinite(lon) || Math.abs(lat) > 90 || (lat >= -80 && lat <= 84)) return null;
    const north = lat > 0, phi = rad(Math.abs(lat)), lam = rad(lon);
    const es = UPS.e * Math.sin(phi);
    const t = Math.tan(Math.PI / 4 - phi / 2) / ((1 - es) / (1 + es)) ** (UPS.e / 2);
    const rho = 2 * UPS.a * UPS.k0 * t / UPS.c;
    const easting = 2000000 + rho * Math.sin(lam), northing = 2000000 + (north ? -1 : 1) * rho * Math.cos(lam);
    const east = easting >= 2000000;
    return { letter: north ? (east ? "Z" : "Y") : (east ? "B" : "A"), north, easting, northing };
  }

  /** UPS back to WGS 84 `[lat, lon]`. */
  function fromUps(north, easting, northing) {
    const dx = easting - 2000000, dy = northing - 2000000, rho = Math.hypot(dx, dy);
    const t = rho * UPS.c / (2 * UPS.a * UPS.k0);
    let phi = Math.PI / 2 - 2 * Math.atan(t);
    for (let i = 0; i < 12; i++) { const es = UPS.e * Math.sin(phi); phi = Math.PI / 2 - 2 * Math.atan(t * ((1 - es) / (1 + es)) ** (UPS.e / 2)); }
    const lon = rho === 0 ? 0 : deg(north ? Math.atan2(dx, -dy) : Math.atan2(dx, dy));
    return [north ? deg(phi) : -deg(phi), lon];
  }

  /**
   * The polar 100 km squares (NGA TM 8358.1): for each UPS letter, the first column letter, the false easting and
   * northing the lettering starts from, and the last column and row letters it uses.
   */
  const UPS_SQUARES = { A: ["J", 800000, 800000, "Z", "Z"], B: ["A", 2000000, 800000, "R", "Z"], Y: ["J", 800000, 1300000, "Z", "P"], Z: ["A", 2000000, 1300000, "J", "P"] };
  const letterAt = c => c.charCodeAt(0) - 65;

  /** A polar place's MGRS parts: no zone, the UPS letter as its band. */
  function polarMgrs(lat, lon) {
    const p = toUps(lat, lon);
    if (!p) return null;
    const [low, fe, fn] = UPS_SQUARES[p.letter];
    let row = Math.floor((p.northing - fn) / 100000);
    if (row > 7) row += 1;     // no I
    if (row > 13) row += 1;    // no O
    let col = letterAt(low) + Math.floor((p.easting - fe) / 100000);
    if (p.easting < 2000000) { if (col > 11) col += 3; if (col > 20) col += 2; }    // no M, N, O; no V, W
    else { if (col > 2) col += 2; if (col > 7) col += 1; if (col > 11) col += 3; }  // no D, E; no I; no M, N, O
    return { zone: "", band: p.letter, square: String.fromCharCode(65 + col, 65 + row), easting: Math.floor(p.easting % 100000), northing: Math.floor(p.northing % 100000) };
  }

  /** A polar MGRS reference back to `[lat, lon]`, the middle of its square at the precision given; null if not one. */
  function fromPolarMgrs(text) {
    const m = /^\s*([ABYZ])\s*([A-HJ-NP-Z])([A-HJ-NP-Z])\s*(\d*)\s*(\d*)\s*$/i.exec(String(text || ""));
    if (!m) return null;
    const letter = m[1].toUpperCase(), c2 = m[2].toUpperCase(), c3 = m[3].toUpperCase();
    const [low, fe, fn, high, top] = UPS_SQUARES[letter];
    const col = letterAt(c2), row = letterAt(c3);
    if (col < letterAt(low) || col > letterAt(high) || "DEMNVW".includes(c2) || row > letterAt(top)) return null;
    const digits = m[4] + m[5];
    if (digits.length % 2 || digits.length > 10) return null;
    const half = digits.length / 2, scale = 10 ** (5 - half), mid = (half ? scale : 100000) / 2;
    let northing = row * 100000 + fn;
    if (row > 8) northing -= 100000;
    if (row > 14) northing -= 100000;
    let easting = (col - letterAt(low)) * 100000 + fe;
    if (low !== "A") { if (col > 11) easting -= 300000; if (col > 20) easting -= 200000; }
    else { if (col > 2) easting -= 200000; if (col > 8) easting -= 100000; if (col > 11) easting -= 300000; }
    easting += (half ? Number(digits.slice(0, half)) * scale : 0) + mid;
    northing += (half ? Number(digits.slice(half)) * scale : 0) + mid;
    return fromUps(letter === "Y" || letter === "Z", easting, northing);
  }

  const MGRS_COLS = ["ABCDEFGH", "JKLMNPQR", "STUVWXYZ"], MGRS_ROWS = "ABCDEFGHJKLMNPQRSTUV";

  /** WGS 84 to MGRS's parts: `{ zone, band, square, easting, northing }`, the last two within the square, in metres. */
  function toMgrs(lat, lon) {
    const u = toUtm(lat, lon);
    if (!u) return polarMgrs(lat, lon);
    const col = MGRS_COLS[(u.zone - 1) % 3][Math.floor(u.easting / 100000) - 1];
    const row = MGRS_ROWS[(Math.floor(u.northing / 100000) + (u.zone % 2 === 0 ? 5 : 0)) % 20];
    return { zone: u.zone, band: u.band, square: col + row, easting: Math.floor(u.easting % 100000), northing: Math.floor(u.northing % 100000) };
  }

  /**
   * An MGRS or USNG reference back to `[lat, lon]`: the middle of the square it names at the precision given, which is
   * nearer the place than its corner by half a square; null if it is not one.
   */
  function fromMgrs(text) {
    const m = /^\s*(\d{1,2})\s*([C-HJ-NP-X])\s*([A-HJ-NP-Z])([A-HJ-NP-V])\s*(\d*)\s*(\d*)\s*$/i.exec(String(text || ""));
    if (!m) return null;
    const zone = Number(m[1]), band = m[2].toUpperCase();
    if (zone < 1 || zone > 60) return null;
    let digits = m[5] + m[6];
    if (digits.length % 2 || digits.length > 10) return null;
    const half = digits.length / 2, scale = 10 ** (5 - half);
    const ce = MGRS_COLS[(zone - 1) % 3].indexOf(m[3].toUpperCase()), rr = MGRS_ROWS.indexOf(m[4].toUpperCase());
    if (ce < 0 || rr < 0) return null;
    const easting = (ce + 1) * 100000 + (half ? Number(digits.slice(0, half)) * scale : 0) + (half ? scale : 100000) / 2;
    let northing = ((rr - (zone % 2 === 0 ? 5 : 0) + 20) % 20) * 100000 + (half ? Number(digits.slice(half)) * scale : 0) + (half ? scale : 100000) / 2;
    const north = band >= "N";
    // The row letters repeat every 2,000 km: the band says which repetition.
    const bandLat = -80 + BANDS.indexOf(band) * 8;
    const floor = toUtm(bandLat, (zone - 1) * 6 - 180 + 3, zone);
    // The band's lowest northing is on the zone's central meridian; a square's corner may sit up to a square below it.
    const least = floor ? floor.northing : 0;
    while (northing < least - 100000) northing += 2000000;
    return fromUtm(zone, north, easting, northing);
  }

  /**
   * A place written in each of Coordinate Conversion's notations (format §5.20): `dd`, `ddm`, `dms` with hemispheres,
   * `utm` as zone and band, `mgrs` run together and `usng` spaced; `xy` is the map's own, given apart.
   */
  function coordinateFormats(lat, lon, lang = "en", patterns = {}) {
    const out = {};
    const num = (v, d) => new Intl.NumberFormat(lang, { minimumFractionDigits: d, maximumFractionDigits: d, useGrouping: false }).format(v);
    const ns = lat < 0 ? "S" : "N", ew = lon < 0 ? "W" : "E";
    const la = Math.abs(lat), lo = Math.abs(lon);
    out.dd = `${num(la, 5)}° ${ns}, ${num(lo, 5)}° ${ew}`;
    const dm = v => { const d = Math.floor(v); let mm = (v - d) * 60; if (Number(mm.toFixed(3)) >= 60) return `${d + 1}° ${num(0, 3)}′`; return `${d}° ${num(mm, 3)}′`; };
    out.ddm = `${dm(la)} ${ns}, ${dm(lo)} ${ew}`;
    const dms = v => {
      let d = Math.floor(v), mm = Math.floor((v - d) * 60), s = ((v - d) * 60 - mm) * 60;
      if (Number(s.toFixed(1)) >= 60) { s = 0; mm += 1; }
      if (mm >= 60) { mm = 0; d += 1; }
      return `${d}° ${mm}′ ${num(s, 1)}″`;
    };
    out.dms = `${dms(la)} ${ns}, ${dms(lo)} ${ew}`;
    const u = toUtm(lat, lon), p = u ? null : toUps(lat, lon);
    out.utm = u ? `${u.zone}${u.band} ${Math.floor(u.easting)} ${Math.floor(u.northing)}` : p ? `${p.letter} ${Math.floor(p.easting)} ${Math.floor(p.northing)}` : "";
    const g = toMgrs(lat, lon);
    const five = v => String(v).padStart(5, "0");
    out.mgrs = g ? `${g.zone}${g.band}${g.square}${five(g.easting)}${five(g.northing)}` : "";
    out.usng = g ? `${g.zone}${g.band} ${g.square} ${five(g.easting)} ${five(g.northing)}` : "";
    // Longitude and latitude, signed, as the format's `xy` is ("Long-Lat" in 318 of 328 widgets, §5.35 step 34).
    out.xy = `${num(lon, 5)}, ${num(lat, 5)}`;
    for (const [name, pattern] of Object.entries(isObject(patterns) ? patterns : {})) {
      const text = coordinatePattern(name, pattern, lat, lon);
      if (text !== null) out[name] = text;
    }
    return out;
  }

  /**
   * The letters an author's pattern puts a place's parts in, for each notation (format §5.20, §5.35 step 34): Y and X
   * the latitude's and longitude's degrees, A and B their minutes (DDM), A B and C D minutes and seconds (DMS), N and E
   * the hemispheres; in UTM Z the zone, B the band, X and Y easting and northing; in MGRS and USNG Z the zone and band,
   * S the square. A run of letters is the place's only when every letter in it is one of these — "Nord" is the
   * author's word, "ZSXY" four parts.
   */
  const PATTERN_LETTERS = Object.freeze({ dd: "YXNE", ddm: "YAXBNE", dms: "YABXCDNE", xy: "XY", utm: "ZBXY", mgrs: "ZSXY", usng: "ZSXY" });

  /** A place written in an author's pattern, or null where the notation has none or the place is outside it. */
  function coordinatePattern(name, pattern, lat, lon) {
    const letters = PATTERN_LETTERS[name];
    const text = typeof pattern === "string" ? pattern.replace(/[\u200e\u200f]/g, "") : "";
    if (!letters || !text.trim() || !Number.isFinite(lat) || !Number.isFinite(lon)) return null;
    const runs = text.split(/([A-Za-z]+)/);
    const used = new Set(runs.filter((r, i) => i % 2 && [...r].every(c => letters.includes(c))).join(""));
    const signed = { lat: !used.has("N"), lon: !used.has("E") };
    const parts = {};
    const angle = (v, axis, d, m, sec) => {
      const neg = v < 0 && signed[axis] ? "-" : "", a = Math.abs(v);
      if (name === "dd" || name === "xy") parts[d] = neg + a.toFixed(5);
      else if (name === "ddm") {
        let dg = Math.floor(a), mm = Number(((a - dg) * 60).toFixed(3));
        if (mm >= 60) { dg += 1; mm = 0; }
        parts[d] = neg + dg; parts[m] = mm.toFixed(3);
      } else {
        let dg = Math.floor(a), mm = Math.floor((a - dg) * 60), ss = Number((((a - dg) * 60 - mm) * 60).toFixed(1));
        if (ss >= 60) { ss = 0; mm += 1; }
        if (mm >= 60) { mm = 0; dg += 1; }
        parts[d] = neg + dg; parts[m] = String(mm); parts[sec] = ss.toFixed(1);
      }
    };
    if (["dd", "ddm", "dms", "xy"].includes(name)) {
      angle(lat, "lat", "Y", "A", "B");
      angle(lon, "lon", "X", name === "ddm" ? "B" : "C", "D");
      parts.N = lat < 0 ? "S" : "N"; parts.E = lon < 0 ? "W" : "E";
    } else if (name === "utm") {
      const u = toUtm(lat, lon), p = u ? null : toUps(lat, lon);
      if (!u && !p) return null;
      Object.assign(parts, u ? { Z: String(u.zone), B: u.band, X: String(Math.floor(u.easting)), Y: String(Math.floor(u.northing)) }
        : { Z: "", B: p.letter, X: String(Math.floor(p.easting)), Y: String(Math.floor(p.northing)) });
    } else {
      const g = toMgrs(lat, lon);
      if (!g) return null;
      Object.assign(parts, { Z: `${g.zone}${g.band}`, S: g.square, X: String(g.easting).padStart(5, "0"), Y: String(g.northing).padStart(5, "0") });
    }
    return runs.map((r, i) => (i % 2 && [...r].every(c => letters.includes(c)) ? [...r].map(c => parts[c] ?? "").join("") : r)).join("");
  }

  /**
   * What a reader typed, as `[lat, lon]`, or null: decimal degrees or degrees, minutes and seconds — latitude first,
   * as the widget's input format has it, a hemisphere letter or a sign for each — UTM as `36S 487814 4418000`, or an
   * MGRS or USNG reference. A comma is a decimal mark only where no other separates the two numbers.
   */
  function parseCoordinate(text, lonFirst = false) {
    const s = String(text || "").trim().replace(/[\u200e\u200f]/g, "");
    if (!s) return null;
    const g = fromMgrs(s) || fromPolarMgrs(s);
    if (g) return g;
    const ups = /^([ABYZ])\s+(\d{6,7}(?:[.,]\d+)?)\s*(?:m?E)?\s+(\d{6,7}(?:[.,]\d+)?)\s*(?:m?N)?$/i.exec(s);
    if (ups) {
      const at = fromUps("YZ".includes(ups[1].toUpperCase()), Number(ups[2].replace(",", ".")), Number(ups[3].replace(",", ".")));
      return Math.abs(at[0]) > 80 ? at : null;
    }
    const u = /^(\d{1,2})\s*([C-HJ-NP-X])\s+(\d{3,7}(?:[.,]\d+)?)\s*(?:m?E)?\s+(\d{1,8}(?:[.,]\d+)?)\s*(?:m?N)?$/i.exec(s);
    if (u) {
      const zone = Number(u[1]);
      if (zone < 1 || zone > 60) return null;
      return fromUtm(zone, u[2].toUpperCase() >= "N", Number(u[3].replace(",", ".")), Number(u[4].replace(",", ".")));
    }
    // Two angles, parted by a semicolon or slash; by a comma and a space; by a hemisphere letter between them; by a
    // lone comma; or, for two plain numbers, by a space.
    const pair = () => {
      for (const re of [/\s*[;/]\s*/, /\s*,\s+/]) { const q = s.split(re); if (q.length === 2) return q; }
      const lead = /^([NSEW][^NSEW]+?)\s*,?\s*([NSEW].+)$/i.exec(s);
      if (lead) return [lead[1], lead[2]];
      const h = /^(.*?\d[^NSEW]*[NSEW])\s*,?\s*(.+)$/i.exec(s);
      if (h && /\d/.test(h[2])) return [h[1], h[2]];
      const c = s.split(",");
      if (c.length === 2) return c;
      if (c.length === 4) return [`${c[0]}.${c[1]}`, `${c[2]}.${c[3]}`];
      const w = s.split(/\s+/);
      return w.length === 2 ? w : null;
    };
    const parts = pair();
    if (!parts) return null;
    const angle = p => {
      const t = p.trim().toUpperCase().replace(/(\d),(\d)/g, "$1.$2");
      const hemi = /([NSEW])\s*$/.exec(t) || /^([NSEW])\s*/.exec(t);
      const nums = (t.match(/[-+]?\d+(?:\.\d+)?/g) || []).map(Number);
      if (!nums.length || nums.length > 3) return null;
      const [d, mm = 0, ss = 0] = nums;
      if (mm < 0 || mm >= 60 || ss < 0 || ss >= 60) return null;
      let v = Math.abs(d) + mm / 60 + ss / 3600;
      if (d < 0 || /^-/.test(t) || (hemi && "SW".includes(hemi[1]))) v = -v;
      return { v, hemi: hemi ? hemi[1] : "" };
    };
    const [a, b] = parts.map(angle);
    if (!a || !b) return null;
    const axis = x => (!x.hemi ? "" : "NS".includes(x.hemi) ? "lat" : "lon");
    if (axis(a) && axis(a) === axis(b)) return null;
    // Latitude first — longitude first where the widget reads `xy` — unless the hemispheres say which is which.
    const swapped = a.hemi || b.hemi ? (a.hemi && "EW".includes(a.hemi)) || (b.hemi && "NS".includes(b.hemi)) : lonFirst;
    const [lat, lon] = swapped ? [b.v, a.v] : [a.v, b.v];
    if (Math.abs(lat) > 90 || Math.abs(lon) > 180) return null;
    return [lat, lon];
  }

  const api = { utmZone, toUtm, fromUtm, toUps, fromUps, toMgrs, fromMgrs, fromPolarMgrs, coordinateFormats, coordinatePattern, parseCoordinate };
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaCoordinates = api;
})(typeof window !== "undefined" ? window : globalThis);
