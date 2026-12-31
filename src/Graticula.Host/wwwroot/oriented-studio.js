/*
  Studio's oriented imagery — ADR-374. Two places: Settings › Feature layer › Oriented imagery, where a layer of camera
  points is told what its pictures are and where they are kept; and New item › Oriented imagery layer, which makes such a
  layer from photographs, reading in each file where the camera stood and which way it looked.

  What a photograph says is read here, in the browser, before anything is sent: the Exif tags of position, direction, lens
  and time (CIPA DC-008), the photo sphere's own heading (Google's Photo Sphere XMP metadata) and the tilt a drone writes
  beside them (DJI's published XMP names). The layer is made through the doors Studio already has: a hosted layer by
  /admin/hosted/define, its properties by /admin/layers/{name}/oriented-imagery, its rows and pictures by the layer's own
  addFeatures and addAttachment.

  Its own file, and every name in it starts with `oist`: Studio's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  // ------------------------------------------------------------------------------------------------ what a photograph says

  const EXIF = { 0x0112: "orientation", 0x0132: "changed", 0x9003: "taken", 0x9011: "offset", 0x920a: "focal", 0xa002: "w", 0xa003: "h", 0xa405: "focal35" };
  const GPS = { 1: "latRef", 2: "lat", 3: "lonRef", 4: "lon", 5: "altRef", 6: "alt", 16: "headingRef", 17: "heading" };

  /** The Exif tags and the XMP text of a JPEG's first bytes; {} for a file that has none. */
  function oistSegments(buffer) {
    const v = new DataView(buffer), out = { exif: {}, xmp: "", w: 0, h: 0 };
    if (v.byteLength < 4 || v.getUint16(0) !== 0xffd8) return out;
    for (let at = 2; at + 4 <= v.byteLength;) {
      if (v.getUint8(at) !== 0xff) break;
      const marker = v.getUint8(at + 1);
      if (marker === 0xff) { at++; continue; }
      if (marker === 0xda || marker === 0xd9) break;
      const length = v.getUint16(at + 2), body = at + 4, end = Math.min(v.byteLength, at + 2 + length);
      if (length < 2) break;
      const text = (from, n) => { let s = ""; for (let i = from; i < Math.min(end, from + n); i++) s += String.fromCharCode(v.getUint8(i)); return s; };
      if (marker === 0xe1 && text(body, 6) === "Exif\0\0") { try { out.exif = tiff(v, body + 6, end); } catch { /* a length that runs past the file: nothing of it is trusted */ } }
      if (marker === 0xe1 && text(body, 28) === "http://ns.adobe.com/xap/1.0/") out.xmp = text(body + 29, end - body - 29);
      if (marker >= 0xc0 && marker <= 0xcf && ![0xc4, 0xc8, 0xcc].includes(marker) && body + 5 <= end) { out.h = v.getUint16(body + 1); out.w = v.getUint16(body + 3); }
      at += 2 + length;
    }
    return out;
  }

  function tiff(v, base, end) {
    const little = v.getUint16(base) === 0x4949, u16 = at => v.getUint16(base + at, little), u32 = at => v.getUint32(base + at, little), out = {};
    if (u16(2) !== 42) return out;
    const read = (dir, wanted, depth) => {
      if (dir < 8 || depth > 2) return;
      for (let i = 0, n = u16(dir); i < n; i++) {
        const e = dir + 2 + 12 * i, tag = u16(e), type = u16(e + 2), count = u32(e + 4);
        if (tag === 0x8769) { read(u32(e + 8), EXIF, depth + 1); continue; }
        if (tag === 0x8825) { read(u32(e + 8), GPS, depth + 1); continue; }
        const name = wanted[tag], size = { 1: 1, 2: 1, 3: 2, 4: 4, 5: 8, 9: 4, 10: 8 }[type];
        if (!name || !size || count > 64) continue;
        const at = size * count <= 4 ? e + 8 : u32(e + 8), one = i2 => {
          const p = at + i2 * size;
          if (type === 5 || type === 10) { const a = type === 5 ? u32(p) : v.getInt32(base + p, little), b = type === 5 ? u32(p + 4) : v.getInt32(base + p + 4, little); return b ? a / b : NaN; }
          return type === 3 ? u16(p) : type === 4 ? u32(p) : v.getUint8(base + p);
        };
        if (base + at + size * count > end) continue;
        const all = Array.from({ length: count }, (_, k) => one(k));
        out[name] = type === 2 ? String.fromCharCode(...all).replace(/\0.*$/s, "").trim() : count === 1 ? all[0] : all;
      }
    };
    read(u32(4), EXIF, 0);
    return out;
  }

  const within = (n, lo, hi) => typeof n === "number" && Number.isFinite(n) && n >= lo && n <= hi;

  /** A value of the XMP, written as an attribute or as an element, whatever its prefix. */
  function xmp(text, name) {
    const m = new RegExp(`[\\w-]+:${name}(?:\\s*=\\s*["']|>)\\s*([^"'<]+)`).exec(text || "");
    return m ? m[1].trim() : null;
  }

  /** Where and how a photograph was taken, as the oriented imagery fields say it; null for what it does not say. */
  function oistRead(buffer) {
    const { exif: e, xmp: x, w: codedW, h: codedH } = oistSegments(buffer), number = name => { const s = xmp(x, name), n = s === null ? NaN : Number(s); return Number.isFinite(n) ? n : null; };
    const degrees = (list, ref, far) => (Array.isArray(list) && list.length === 3 && list.every(Number.isFinite) ? (list[0] + list[1] / 60 + list[2] / 3600) * (ref === far ? -1 : 1) : null);
    const lat = degrees(e.lat, e.latRef, "S"), lon = degrees(e.lon, e.lonRef, "W"), placed = within(lat, -85.05, 85.05) && within(lon, -180, 180) && !(lat === 0 && lon === 0);
    // A picture held on its side is shown upright, so its width is what is upright.
    const side = e.orientation >= 5 && e.orientation <= 8, w = (side ? codedH : codedW) || 0, h = (side ? codedW : codedH) || 0;
    const round = /^equirectangular$/i.test(xmp(x, "ProjectionType") || "");
    const tilt = number("GimbalPitchDegree"), yaw = number("GimbalYawDegree"), sphere = number("PoseHeadingDegrees");
    const turn = round && sphere !== null ? sphere : within(e.heading, 0, 360) ? e.heading : yaw;
    // The 35 mm focal length is told by the diagonal of the frame, which is 43.27 mm.
    const f = within(e.focal35, 1, 5000) ? e.focal35 : null, wide = !round && f && w && h ? 2 * Math.atan(43.27 / 2 / f * w / Math.hypot(w, h)) * 180 / Math.PI : null;
    const t = /^(\d{4}):(\d\d):(\d\d) (\d\d):(\d\d):(\d\d)/.exec(e.taken || e.changed || ""), zone = /^[+-]\d\d:\d\d$/.test(e.offset || "") ? e.offset : "";
    const taken = t ? Date.parse(`${t[1]}-${t[2]}-${t[3]}T${t[4]}:${t[5]}:${t[6]}${zone}`) : NaN;
    const pitch = tilt === null ? null : Math.min(180, Math.max(0, 90 + tilt)), up = number("RelativeAltitude");
    return {
      lon: placed ? lon : null, lat: placed ? lat : null, heading: turn === null || turn === undefined ? null : ((turn % 360) + 360) % 360,
      magnetic: !(round && sphere !== null) && within(e.heading, 0, 360) && e.headingRef === "M",
      pitch, roll: number("GimbalRollDegree"), height: up !== null && up > 0 ? up : null, hfov: wide, w, h, taken: Number.isFinite(taken) ? taken : null,
      kind: round ? "360" : pitch === null ? "Horizontal" : pitch < 20 ? "Nadir" : pitch < 70 ? "Oblique" : "Horizontal",
    };
  }

  /** The kind most of the photographs are. */
  function oistKind(photos) {
    const n = {};
    for (const p of photos) n[p.kind] = (n[p.kind] || 0) + 1;
    return Object.keys(n).sort((a, b) => n[b] - n[a])[0] || "Horizontal";
  }

  /** The feature of a photograph: a point in longitude and latitude with the fields its camera fills. */
  function oistFeature(p, i, kind) {
    // A round picture among flat ones, or the other way about, says so itself.
    const odd = (p.kind === "360") !== (kind === "360") ? p.kind : null;
    const set = { orientedimagerytype: odd, name: p.name, sequenceorder: i + 1, acquisitiondate: p.taken, cameraheading: p.heading, camerapitch: p.pitch, cameraroll: p.roll, cameraheight: p.height, horizontalfieldofview: p.hfov };
    return { geometry: { x: p.lon, y: p.lat, spatialReference: { wkid: 4326 } }, attributes: Object.fromEntries(Object.entries(set).filter(([, v]) => v !== null && v !== undefined).map(([k, v]) => [k, typeof v === "number" && !Number.isInteger(v) ? Math.round(v * 1e6) / 1e6 : v])) };
  }

  /** The columns of a layer made from photographs. */
  const COLUMNS = [["name", "Text"], ["acquisitiondate", "Date"], ["cameraheading", "Double"], ["camerapitch", "Double"], ["cameraroll", "Double"], ["cameraheight", "Double"], ["horizontalfieldofview", "Double"], ["sequenceorder", "Integer"], ["orientedimagerytype", "Text"]];

  // ------------------------------------------------------------------------------------------------ what a layer says

  const KINDS = [["Horizontal", "Horizontal"], ["Oblique", "Oblique"], ["Nadir", "Straight down"], ["360", "360 degrees"], ["Inspection", "Inspection"],
    ["TerrestrialFrameVideo", "Video from the ground"], ["Terrestrial360Video", "360 degree video from the ground"], ["AerialFrameVideo", "Video from the air"], ["Aerial360Video", "360 degree video from the air"]];
  const NUMBERS = {
    reach: [["farDistance", "Far distance (meters)"], ["nearDistance", "Near distance (meters)"], ["maximumDistance", "Farthest a camera is looked for (meters)"]],
    camera: [["cameraHeading", "Heading (degrees from north)"], ["cameraPitch", "Pitch (0 looks down, 90 level)"], ["cameraRoll", "Roll (degrees)"], ["cameraHeight", "Height above ground (meters)"],
      ["horizontalFieldOfView", "Horizontal field of view (degrees)"], ["verticalFieldOfView", "Vertical field of view (degrees)"], ["imageRotation", "Turn of the picture (degrees)"], ["coveragePercent", "Edge left out (percent)"]],
  };
  const PATHS = [["imagePath", "Text before a picture's path", "Text after a picture's path"], ["videoPath", "Text before a video's path", "Text after a video's path"], ["depthImagePath", "Text before a depth picture's path", "Text after a depth picture's path"]];
  const FIELDS = [["sequenceOrderField", "Order of the pictures"], ["referenceIDField", "Name a drawing keeps for its picture"]];

  /** The least and most each number may be, as the server takes them (OrientedImageryProperties.cs). */
  const LIMITS = { cameraHeading: [-999, 360], cameraHeight: [0, 1000000], cameraPitch: [0, 180], cameraRoll: [-90, 90], coveragePercent: [-50, 50], farDistance: [0, 1000000], horizontalFieldOfView: [0, 360], imageRotation: [-360, 360], maximumDistance: [0, 1000000], nearDistance: [0, 1000000], verticalFieldOfView: [0, 180] };

  /** The properties the form says, over those the layer has: an emptied box takes its property away, the rest stays. */
  function oistProperties(had, said) {
    const out = { ...(had || {}) };
    for (const [name, value] of Object.entries(said)) if (value === "" || value === null || value === undefined) delete out[name]; else out[name] = value;
    // The order of the pictures has an older name and a newer one, a list, which wins where both are: the form shows and
    // sets one field, so a field chosen here takes the list's place, and one left as it was leaves the list alone.
    if ("sequenceOrderField" in said && had && Array.isArray(had.sequenceOrderFields)) {
      if (said.sequenceOrderField === oistOrder(had)) { if (had.sequenceOrderField === undefined) delete out.sequenceOrderField; } else delete out.sequenceOrderFields;
    }
    return out;
  }

  /** The field a layer's pictures are ordered by. */
  function oistOrder(p) { return ((Array.isArray(p.sequenceOrderFields) && p.sequenceOrderFields[0]) || {}).field || p.sequenceOrderField || ""; }

  const pure = { oistOrder, oistSegments, oistRead, oistKind, oistFeature, oistProperties, COLUMNS, KINDS };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }
  root.GraticulaOrientedStudio = pure;

  const $ = id => document.getElementById(id), esc = s => root.h(s);
  const T = (key, ...values) => (root.GraticulaI18n && typeof root.GraticulaI18n.t === "function" ? root.GraticulaI18n.t(key, ...values) : String(key).replace(/\{(\d+)\}/g, (_, i) => String(values[Number(i)] ?? "")));
  const post = (url, body, method = "POST") => root.api(url, { method, headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const adminOf = name => `/admin/layers/${encodeURIComponent(name)}/oriented-imagery`;

  // ------------------------------------------------------------------------------------------------ the settings

  let held = null;

  function say(text, bad = false) {
    const line = $("oistSays");
    if (!line) return;
    line.textContent = "";
    line.classList.toggle("bad-inline", bad);
    if (text) setTimeout(() => { if ($("oistSays") === line) line.textContent = text; }, 30);
  }

  /** Draws the box of a service's point layers; `layers` are the service document's. */
  function oistDraw(box, layers) {
    if (!box) return;
    held = { layers, name: layers[0].name, busy: false };
    box.innerHTML = `<h4 id="oistHead">Oriented imagery</h4>
      <p class="hint">A layer of points where a camera stood can show its pictures: Map Viewer and ArcGIS open the best picture of a place, measure in it and draw in it.</p>
      ${layers.length > 1 ? `<label class="field">Layer<select id="oistLayer">${layers.map(l => `<option value="${esc(l.name)}" translate="no">${esc(l.name)}</option>`).join("")}</select></label>` : ""}
      <div id="oistForm"><p class="hint">reading…</p></div>
      <p class="hint" id="oistSays" role="status" aria-live="polite"></p>`;
    read();
  }

  async function read() {
    const name = held.name, form = $("oistForm");
    try {
      const answer = await root.api(adminOf(name));
      if (!held || held.name !== name || $("oistForm") !== form) return false;
      Object.assign(held, { said: answer, on: !!answer.properties });
      draw();
      return true;
    } catch (e) {
      if ($("oistForm") === form) form.innerHTML = `<p class="bad-inline">${esc(e.message || String(e))}</p>`;
      return false;
    }
  }

  function draw() {
    const { said, on } = held, p = said.properties || {}, form = $("oistForm"), defaults = (root.GraticulaOriented || {}).DEFAULTS || {}, kind = root.GraticulaOriented ? root.GraticulaOriented.kindOf(p.orientedImageryType || "Horizontal") : "";
    if (!said.suits && !on) { form.innerHTML = `<p class="hint">${esc(said.why)}</p>`; return; }
    const usual = defaults[kind] || {}, option = (v, label, chosen, data) => `<option value="${esc(v)}"${data ? ' translate="no"' : ""}${chosen ? " selected" : ""}>${data ? esc(label) : label}</option>`;
    const shown = { farDistance: "far", nearDistance: "near", cameraPitch: "pitch", cameraRoll: "roll", cameraHeight: "height", horizontalFieldOfView: "hfov", verticalFieldOfView: "vfov" };
    const number = ([name, label]) => { const d = usual[shown[name]]; return `<label class="field">${label}<input type="number" step="any" min="${LIMITS[name][0]}" max="${LIMITS[name][1]}" data-oist="${name}" value="${p[name] ?? ""}"${d === undefined || d === null ? "" : ` placeholder="${esc(d)}"`}></label>`; };
    const field = ([name, label]) => { const now = name === "sequenceOrderField" ? oistOrder(p) : p[name]; return `<label class="field">${label}<select data-oist="${name}">${option("", "None", !now)}${said.fields.map(f => option(f.name, f.alias && f.alias !== f.name ? `${f.alias} (${f.name})` : f.name, now === f.name, true)).join("")}</select></label>`; };
    const place = p.elevationSource || {};
    form.innerHTML = `
      <div class="setting"><span class="q">Status:</span> <span class="val" id="oistState">${on ? "On" : "Off"}</span>
        <button type="button" class="tiny" id="oistToggle" aria-label="${on ? "Turn off oriented imagery" : "Turn on oriented imagery"}">${on ? "Turn off" : "Turn on"}</button></div>
      ${on ? `<div class="oistgrid">
        <label class="field">Kind of pictures<select data-oist="orientedImageryType">${KINDS.map(([v, label]) => option(v, label, v === (p.orientedImageryType || "Horizontal"))).join("")}</select></label>
        ${said.stores ? `<label class="field">Where the pictures are<select id="oistStore">${option("", "At each feature's address", !said.imageStore)}${said.stores.map(s => option(s.id, s.name, s.id === said.imageStore, true)).join("")}${said.imageStore && !said.stores.some(s => s.id === said.imageStore) ? option(said.imageStore, "A data store that is no longer here", true) : ""}</select></label>` : ""}
        ${NUMBERS.reach.map(number).join("")}
        <label class="field">Group the pictures by<select data-oist="timeIntervalUnit">${[["", "Day"], ["Minutes", "Minute"], ["Hours", "Hour"], ["Weeks", "Week"], ["Months", "Month"], ["Years", "Year"]].map(([v, label]) => option(v, label, v === (p.timeIntervalUnit === "Days" ? "" : p.timeIntervalUnit || ""))).join("")}</select></label></div>
        ${said.stores ? `<p class="hint">A data store here is a folder of this server or an S3 bucket, registered in Data stores. Everybody who may see the layer may see the pictures its features name in it.</p>` : ""}
        <details id="oistMore"><summary>What the camera's fields leave out</summary>
          <p class="hint">Used where a feature has no value of its own. An empty box shows what the viewer uses then.</p>
          <div class="oistgrid">${NUMBERS.camera.map(number).join("")}
            <label class="field">Accuracy of the cameras<input type="text" data-oist="orientationAccuracy" value="${esc(p.orientationAccuracy ?? "")}" placeholder="0.5;0.1;1;1;1;0;0;0.1" aria-describedby="oistAccuracyHint" translate="no" spellcheck="false"></label></div>
          <p class="hint" id="oistAccuracyHint">Standard deviations with semicolons between: position and height of the camera (meters), heading, pitch, roll, fields of view (degrees), elevation (meters). With them the viewer says how far a measurement may be out.</p></details>
        <details><summary>Paths, elevation and fields</summary><div class="oistgrid">
          ${PATHS.map(([name, before, after]) => `<label class="field">${before}<input type="text" data-oist="${name}Prefix" value="${esc(p[`${name}Prefix`] ?? "")}" translate="no" spellcheck="false"></label><label class="field">${after}<input type="text" data-oist="${name}Suffix" value="${esc(p[`${name}Suffix`] ?? "")}" translate="no" spellcheck="false"></label>`).join("")}
          <label class="field">Elevation of the ground<select id="oistGround">${option("", "Not known: the ground is level", !place.url && place.constantElevation === undefined)}${option("constant", "One height everywhere", place.constantElevation !== undefined)}${option("url", "An elevation image service", !!place.url)}</select></label>
          <label class="field" id="oistHeightRow"${place.constantElevation === undefined ? " hidden" : ""}>Height (meters)<input type="number" step="any" id="oistHeight" value="${place.constantElevation ?? ""}"></label>
          <label class="field" id="oistUrlRow"${place.url ? "" : " hidden"}>Address of the ImageServer<input type="url" id="oistUrl" value="${esc(place.url ?? "")}" translate="no" spellcheck="false"></label>
          ${FIELDS.map(field).join("")}</div></details>
        <div class="row"><button type="button" class="primary" id="oistSave">Save oriented imagery</button></div>` : ""}`;
  }

  async function send(properties, store, done, focus) {
    if (held.busy) return;
    held.busy = true;
    const mine = held;
    for (const id of ["oistToggle", "oistSave"]) $(id)?.setAttribute("aria-disabled", "true");
    say(T("Saving…"));
    try {
      await post(adminOf(held.name), { properties, ...(store === undefined ? {} : { imageStore: store || null }) }, "PUT");
      if (held !== mine) return;
      const open = [...document.querySelectorAll("#oistForm details")].map(d => d.open);
      await read();
      document.querySelectorAll("#oistForm details").forEach((d, i) => { d.open = !!open[i]; });
      say(done);
    } catch (e) {
      if (held !== mine) return;
      say(e.message || String(e), true);
      for (const id of ["oistToggle", "oistSave"]) $(id)?.removeAttribute("aria-disabled");
    } finally { mine.busy = false; }
    $(focus)?.focus();
  }

  /** Refuses a box: opened to it, the reason under it and tied to it, and the focus in it. */
  function refuse(box, why) {
    const more = box.closest("details");
    if (more) more.open = true;
    box.setAttribute("aria-invalid", "true");
    const p = document.createElement("p");
    p.className = "bad-inline"; p.id = "oistWhy"; p.dataset.oistWhy = ""; p.textContent = why; p.setAttribute("role", "alert");
    (box.closest(".row") || box.closest("label") || box).after(p);
    if (box.hasAttribute("aria-describedby")) box.dataset.described = box.getAttribute("aria-describedby");
    box.setAttribute("aria-describedby", `${box.dataset.described || ""} oistWhy`.trim());
    say("");
    box.focus();
    p.scrollIntoView({ block: "nearest" });
  }

  function saved() {
    const said = {}, form = $("oistForm"), nameOf = box => T(box.closest("label").firstChild.textContent.trim()), whole = v => Number(v).toLocaleString(document.documentElement.lang || undefined);
    for (const box of form.querySelectorAll("[aria-invalid]")) {
      box.removeAttribute("aria-invalid");
      if (box.dataset.described) box.setAttribute("aria-describedby", box.dataset.described); else box.removeAttribute("aria-describedby");
    }
    form.querySelector("[data-oist-why]")?.remove();
    for (const box of $("oistForm").querySelectorAll("[data-oist]")) {
      if (box.type === "number" && !box.checkValidity()) { refuse(box, T("{0}: give a number from {1} to {2}.", nameOf(box), whole(box.min), whole(box.max))); return; }
      said[box.dataset.oist] = box.type === "number" ? (box.value === "" ? "" : Number(box.value)) : box.value.trim();
    }
    if (said.nearDistance !== "" && said.farDistance !== "" && said.nearDistance >= said.farDistance) { refuse(form.querySelector('[data-oist="nearDistance"]'), T("The near distance must be less than the far distance.")); return; }
    const ground = $("oistGround").value, before = (held.said.properties || {}).elevationSource || {}, need = ground === "constant" ? $("oistHeight") : ground === "url" ? $("oistUrl") : null;
    if (need && !need.value.trim()) { refuse(need, T(ground === "constant" ? "Say how high the ground is." : "Say the address of the elevation service.")); return; }
    said.elevationSource = !ground ? "" : ground === "constant" ? { constantElevation: Number(need.value) } : { ...(before.url === need.value.trim() ? before : {}), url: need.value.trim() };
    send(oistProperties(held.said.properties, said), $("oistStore") ? $("oistStore").value : undefined, T("Oriented imagery is saved."), "oistSave");
  }

  document.addEventListener("change", e => {
    if (e.target.id === "oistLayer") { held.name = e.target.value; say(""); $("oistForm").innerHTML = '<p class="hint">reading…</p>'; read(); }
    if (e.target.id === "oistGround") { $("oistHeightRow").hidden = e.target.value !== "constant"; $("oistUrlRow").hidden = e.target.value !== "url"; }
  });
  document.addEventListener("click", e => {
    const b = e.target.closest && e.target.closest("#oistToggle, #oistSave");
    if (!b || !held || b.getAttribute("aria-disabled") === "true") return;
    if (b.id === "oistSave") { saved(); return; }
    if (held.on && !root.confirm(T("Turn off the oriented imagery of {0}? Its features and pictures stay; what is set here about the cameras is lost.", held.name))) return;
    send(held.on ? null : { orientedImageryType: "Horizontal" }, undefined, held.on ? T("Oriented imagery is off.") : T("Oriented imagery is on. Say below what the pictures are."), "oistToggle");
  });

  // ------------------------------------------------------------------------------------------------ a layer from photographs

  let photos = [], work = null;

  /** New item › Oriented imagery layer. `files` are photographs dropped on the first screen, if any. */
  function oistNew(files) {
    photos = [];
    work = null;
    $("addItemTitle").textContent = "Create an oriented imagery layer";
    $("addItemFoot").innerHTML = `<button type="button" class="ghost" id="itemBack">Back</button><span class="fill"></span>
      <button type="button" class="ghost" id="itemCancel">Cancel</button><button type="button" class="primary" id="itemSubmit" disabled>Create the layer</button>`;
    $("addItemBody").innerHTML = `
      <p class="hint">Choose photographs whose files say where they were taken: a phone with its location on, a 360 degree camera or a drone writes it. Each becomes a point with its picture attached, private until you share it.
        For pictures already on a server, publish a layer or a CSV of the camera points and turn oriented imagery on in its Settings.</p>
      <form id="oistNew" autocomplete="off">
        <label class="field">Photographs<input id="oistFiles" type="file" accept=".jpg,.jpeg,image/jpeg" multiple aria-describedby="oistFound"></label>
        <div id="oistFound" role="status" aria-live="polite"></div>
        <div class="row"><label class="field">Name<input type="text" id="oistName" required pattern="[A-Za-z0-9][A-Za-z0-9_\\-]{0,39}" title="Letters, digits, _ and -, starting with a letter or digit" placeholder="street_pictures"></label>
          <label class="field">Kind of pictures<select id="oistKindOf">${KINDS.slice(0, 5).map(([v, label]) => `<option value="${v}">${label}</option>`).join("")}</select></label>
          <label class="field">Camera height above ground (meters)<input type="number" id="oistCameraHeight" min="0" max="10000" step="any" value="1.8" aria-describedby="oistHeightHint"></label></div>
        <p class="hint" id="oistHeightHint">Used for the photographs that do not say their height; a drone's do.</p>
      </form>
      <div id="oistResult" role="status" aria-live="polite"></div>`;
    $("itemBack").addEventListener("click", () => { if (!work) root.oistBack(); });
    $("itemCancel").addEventListener("click", () => { if (work) { work.stopped = true; return; } $("addItem").close(); });
    $("itemSubmit").addEventListener("click", () => $("oistNew").requestSubmit());
    $("oistNew").addEventListener("submit", make);
    $("oistFiles").addEventListener("change", e => { take([...e.target.files]); });
    if (files && files.length) take(files);
  }

  async function take(files) {
    const box = $("oistFound");
    photos = [];
    box.innerHTML = `<p class="hint">${esc(T("Reading {0} files…", files.length))}</p>`;
    for (const file of files) {
      // What is wanted stands in the file's first segments; the picture itself is not read here.
      try { photos.push({ file, name: file.name, ...oistRead(await file.slice(0, 393216).arrayBuffer()) }); } catch { photos.push({ file, name: file.name, lon: null, kind: "Horizontal" }); }
    }
    if ($("oistFound") !== box) return;
    const placed = photos.filter(p => p.lon !== null), lost = photos.filter(p => p.lon === null), turned = placed.filter(p => p.heading !== null), magnetic = placed.some(p => p.magnetic);
    placed.sort((a, b) => (a.taken ?? Infinity) - (b.taken ?? Infinity) || a.name.localeCompare(b.name, undefined, { numeric: true }));
    photos = placed;
    $("oistKindOf").value = oistKind(placed);
    if (!$("oistName").value && placed.length) $("oistName").value = "pictures_" + new Date(placed[0].taken ?? Date.now()).toISOString().slice(0, 10).replace(/-/g, "_");
    const list = some => `<ul translate="no">${some.map(p => `<li translate="no">${esc(p.name)}</li>`).join("")}</ul>`;
    box.innerHTML = `<p>${esc(!placed.length ? T("None of these photographs says where it was taken.") : placed.length === 1 ? T("1 photograph says where it was taken.") : T("{0} photographs say where they were taken.", placed.length))}</p>
      ${placed.length > turned.length ? `<p class="hint">${esc(placed.length - turned.length === 1 ? T("1 of them does not say which way the camera looked: its picture opens, but nothing can be marked or measured in it.") : T("{0} of them do not say which way the camera looked: their pictures open, but nothing can be marked or measured in them.", placed.length - turned.length))}</p>` : ""}
      ${magnetic ? `<p class="hint">Some directions are from magnetic north and are kept as they are.</p>` : ""}
      ${lost.length ? `<p class="bad-inline"${placed.length ? "" : " hidden"}>${esc(lost.length === 1 ? T("1 photograph has no location and is left out.") : T("{0} photographs have no location and are left out.", lost.length))}</p>
        <details><summary>Show the ones left out</summary>${list(lost)}</details>` : ""}`;
    $("itemSubmit").disabled = !placed.length;
  }

  async function make(event) {
    event.preventDefault();
    if (work || !photos.length) return;
    const name = $("oistName").value.trim(), kind = $("oistKindOf").value, height = $("oistCameraHeight").value, box = $("oistResult"), mine = work = { stopped: false }, inputs = [...$("oistNew").elements];
    inputs.forEach(i => { i.disabled = true; });
    $("itemBack").hidden = true;
    $("itemSubmit").disabled = true;
    $("itemCancel").textContent = "Stop";
    // The button that was pressed is off now: the focus goes to the one that can still be.
    $("itemCancel").focus();
    const stay = e => { e.preventDefault(); mine.stopped = true; };
    $("addItem").addEventListener("cancel", stay);
    box.innerHTML = `<p id="oistDoing" aria-live="off"></p><progress id="oistBar" max="${photos.length}" value="0" aria-labelledby="oistDoing"></progress>`;
    const doing = text => { const p = $("oistDoing"); if (p) p.textContent = text; };
    let base = null, made = null, sent = 0;
    const failed = [];
    try {
      doing(T("Making the layer…"));
      made = await post("/admin/hosted/define", { name, geometryType: "Point", sharing: "private", srid: 4326, fields: COLUMNS.map(([n, type]) => ({ name: n, type, nullable: true })) });
      await post(adminOf(name), { properties: { orientedImageryType: kind, ...(height === "" ? {} : { cameraHeight: Number(height) }), sequenceOrderField: "sequenceorder" } }, "PUT");
      base = made.services.feature;
      const rows = photos.map((p, i) => oistFeature(p, i, kind)), ids = [];
      for (let i = 0; i < rows.length; i += 200) {
        const said = await root.api(`${base}/addFeatures`, { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: new URLSearchParams({ f: "json", features: JSON.stringify(rows.slice(i, i + 200)) }) });
        if (said.error) throw new Error(said.error.message);
        for (const one of said.addResults) { if (!one.success) throw new Error((one.error && one.error.description) || T("A point was refused.")); ids.push(one.objectId); }
      }
      // Two at a time: a photograph is megabytes, and the reader's line is what it waits for.
      let next = 0;
      const lane = async () => {
        for (;;) {
          const i = next++;
          if (i >= photos.length || mine.stopped) return;
          const body = new FormData();
          body.append("f", "json");
          body.append("attachment", photos[i].file, photos[i].name);
          try {
            const said = await root.api(`${base}/${ids[i]}/addAttachment`, { method: "POST", body });
            if (said.error || !(said.addAttachmentResult || {}).success) throw new Error(((said.error || (said.addAttachmentResult || {}).error || {}).message) || T("The picture was refused."));
            sent++;
          } catch (e) { failed.push({ id: ids[i], name: photos[i].name, why: e.message || String(e) }); }
          if ($("oistBar")) $("oistBar").value = sent + failed.length;
          doing(T("Sending the pictures: {0} of {1}", sent, photos.length));
        }
      };
      await Promise.all([lane(), lane()]);
      // A camera without its picture would only disappoint whoever presses it.
      const without = [...failed.map(f => f.id), ...(mine.stopped ? ids.slice(Math.min(next, ids.length)) : [])];
      if (without.length) await root.api(`${base}/deleteFeatures`, { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: new URLSearchParams({ f: "json", objectIds: without.join(",") }) });
      done(name, made, sent, failed, mine.stopped);
    } catch (e) {
      box.innerHTML = `<p class="bad-inline">${esc(e.message || String(e))}</p>${made ? `<p class="hint">${esc(T("The layer {0} was made and is in your content; delete it there before trying again under this name.", name))}</p>` : ""}`;
      inputs.forEach(i => { i.disabled = false; });
      $("itemBack").hidden = false;
      $("itemSubmit").disabled = false;
      $("itemCancel").textContent = "Cancel";
      $("itemSubmit").focus();
    } finally { work = null; $("addItem").removeEventListener("cancel", stay); }
    if (made && typeof root.loadLayers === "function") root.loadLayers();
  }

  function done(name, made, sent, failed, stopped) {
    const path = made.services.feature.replace(/^\/rest\/services\//, "").replace(/\/FeatureServer.*$/, "");
    $("oistResult").innerHTML = `<h3 tabindex="-1" id="oistDone">${esc(stopped ? T("Stopped. {0} has the pictures sent until then.", name) : T("{0} is ready.", name))}</h3>
      <p>${esc(sent === 1 ? T("1 picture") : T("{0} pictures", sent))}</p>
      ${failed.length ? `<p class="bad-inline">${esc(failed.length === 1 ? T("1 picture was refused, and its point was removed.") : T("{0} pictures were refused, and their points were removed.", failed.length))}</p><details><summary>Show why</summary><ul translate="no">${failed.map(f => `<li>${esc(f.name)}: ${esc(f.why)}</li>`).join("")}</ul></details>` : ""}
      <div class="row"><a class="btn primary" href="/studio/webmap.html?service=${encodeURIComponent(path)}">Open in Map Viewer</a> <a class="btn" href="/studio/service/${path.split("/").map(encodeURIComponent).join("/")}">Open its page</a></div>`;
    $("itemSubmit").hidden = true;
    $("itemCancel").textContent = "Close";
    $("oistNew").hidden = true;
    $("oistDone").focus();
  }

  Object.assign(root, { oistDraw, oistNew });
})(typeof window === "undefined" ? globalThis : window);
