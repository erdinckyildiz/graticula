/*
  Instant Apps' further tools — ADR-384 §5.7: a floor filter, a magnifier, a ring around a place, the pictures of a place, a
  globe that turns, what an observer sees, and the languages an app is written in. ArcGIS's templates have them and its
  experiences do not. Each works over a map or a scene where ArcGIS's does, through one small face over both (`ground`).

  One global, GraticulaInstantTools; instant-widgets.js installs it with the parts it shares.
*/
(function () {
  "use strict";

  const HALF = 6378137, RAD = Math.PI / 180;
  const degrees = ([x, y]) => [x / HALF / RAD, Math.atan(Math.sinh(y / HALF)) / RAD];
  const METRES = { kilometers: 1000, meters: 1, miles: 1609.344, feet: 0.3048 };
  const UNITS = [["kilometers", "Kilometres"], ["meters", "Metres"], ["miles", "Miles"], ["feet", "Feet"]];
  /** A circle on the ground: places in Web Mercator the same distance from one in degrees. */
  function circle([lon, lat], metres, n = 96) {
    const d = metres / HALF, a = lat * RAD, o = lon * RAD, out = [];
    for (let i = 0; i <= n; i++) {
      const b = 2 * Math.PI * (i % n) / n, y = Math.asin(Math.sin(a) * Math.cos(d) + Math.cos(a) * Math.sin(d) * Math.cos(b));
      const x = o + Math.atan2(Math.sin(b) * Math.sin(d) * Math.cos(a), Math.cos(d) - Math.sin(a) * Math.sin(y));
      out.push([x * HALF, HALF * Math.log(Math.tan(Math.PI / 4 + Math.min(1.4844, Math.max(-1.4844, y)) / 2))]);
    }
    return out;
  }
  const isObject = v => v !== null && typeof v === "object" && !Array.isArray(v);
  const list = v => (Array.isArray(v) ? v : []);

  function install(DRAW, kit, parts) {
    const { h, t, state, whenScene, isScene, token, language, geometryInLayer } = kit;
    const { el, add, theirs, button, pressed, off, number, calm, mapOf, condition, latest, kept } = parts;
    const Dash = window.GraticulaDashboardPage, D = window.GraticulaDashboard, I = window.GraticulaInstant;

    // ------------------------------------------------------------------------------------- a map or a scene, as one

    /** What a tool needs of the map or scene it stands on. */
    function onMap(ctx) {
      const layer = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 960, style: f => f.get("look") });
      ctx.map.addLayer(layer);
      let taking = null;
      return {
        scene: false, ctx, document: ctx.webmap || {},
        layers: () => [...ctx.layers.values()].filter(l => l.info).map(l => ({ id: String(l.op.id), title: l.op.title || l.info.name || "", url: l.url, info: l.info,
          own: (l.op.layerDefinition || {}).definitionExpression || "", op: l.op, visible: l.layer ? l.layer.getVisible() : true })),
        /** Where the reader presses next, in Web Mercator, until `stop`. */
        take(fn) { this.stop(); ctx.claimed = true; taking = e => fn(e.coordinate); ctx.map.on("singleclick", taking); ctx.map.getTargetElement().style.cursor = "crosshair"; },
        stop() { if (!taking) return; ctx.map.un("singleclick", taking); taking = null; ctx.map.getTargetElement().style.cursor = ""; setTimeout(() => { if (!taking) ctx.claimed = false; }, 0); },
        middle: () => ctx.map.getView().getCenter(),
        draw(shapes) {
          layer.getSource().clear();
          for (const s of shapes) {
            const f = new ol.Feature(s.kind === "point" ? new ol.geom.Point(s.at) : new ol.geom.Polygon([s.at]));
            f.set("look", s.kind === "point"
              ? new ol.style.Style({ image: new ol.style.Circle({ radius: 7, fill: new ol.style.Fill({ color: s.colour }), stroke: new ol.style.Stroke({ color: "#ffffff", width: 2.5 }) }) })
              : new ol.style.Style({ stroke: new ol.style.Stroke({ color: s.colour, width: 2.5 }), fill: new ol.style.Fill({ color: s.fill }) }));
            layer.getSource().addFeature(f);
          }
        },
        see(at) { ctx.map.getView().fit(ol.extent.boundingExtent(at), { padding: [40, 40, 40, 40], duration: calm() ? 0 : 400 }); },
        filter: where => condition(ctx, "floors", where),
      };
    }
    function onView(view) {
      const S = window.Graticula.scene, C = S.engine(), marks = new C.CustomDataSource("instant tools");
      view.engine.dataSources.add(marks);
      let taking = null;
      const all = () => view.map.allLayers.toArray();
      return {
        scene: true, view, document: view.map._json || {},
        layers: () => all().filter(l => l.serviceDocument).map(l => ({ id: String(l.id), title: l.title || "", url: l.queryUrl || l.url, info: l.serviceDocument, own: l.definitionExpression || "", op: l._json || {}, layer: l, visible: l.visible !== false })),
        take(fn) { this.stop(); taking = view.on("click", e => { e.stopPropagation(); if (e.mapPoint) fn(S.mercator(e.mapPoint.longitude, e.mapPoint.latitude)); }); },
        stop() { if (taking) taking.remove(); taking = null; },
        middle: () => { const c = view.center; return c && Number.isFinite(c.longitude) ? S.mercator(c.longitude, c.latitude) : null; },
        draw(shapes) {
          marks.entities.removeAll();
          for (const s of shapes) {
            const colour = C.Color.fromCssColorString(s.colour);
            if (s.kind === "point") marks.entities.add({ position: C.Cartesian3.fromDegrees(...degrees(s.at)), point: { pixelSize: 12, color: colour, outlineColor: C.Color.WHITE, outlineWidth: 2, heightReference: C.HeightReference.CLAMP_TO_GROUND, disableDepthTestDistance: Number.POSITIVE_INFINITY } });
            else {
              const ring = s.at.map(p => C.Cartesian3.fromDegrees(...degrees(p)));
              marks.entities.add({ polygon: { hierarchy: ring, material: colour.withAlpha(0.2) }, polyline: { positions: ring, width: 3, material: colour, clampToGround: true } });
            }
          }
          view.engine.scene.requestRender();
        },
        see(at) {
          const lon = at.map(p => degrees(p)[0]), lat = at.map(p => degrees(p)[1]);
          view.engine.camera.flyTo({ destination: C.Rectangle.fromDegrees(Math.min(...lon), Math.min(...lat), Math.max(...lon), Math.max(...lat)), duration: calm() ? 0 : 1 });
        },
        /** A floor's condition over each layer's own, the last one's taken off first. */
        async filter(where) {
          for (const l of all()) {
            if (l._gtOwn === undefined && !where.has(String(l.id))) continue;
            if (l._gtOwn === undefined) l._gtOwn = l.definitionExpression || "";
            const w = where.get(String(l.id));
            l.definitionExpression = w ? (l._gtOwn ? `(${l._gtOwn}) AND (${w})` : w) : l._gtOwn;
          }
        },
      };
    }

    /** A tool: it says it waits, then is made over its map or scene; what cannot be made says why. */
    function tool(kind, make) {
      DRAW[`graticula/${kind}`] = (w, frame) => {
        const box = el(`div.giBox.gi-${kind}`, { role: "group", "aria-label": D.stripTags(w.label || "") || t("Tools") });
        const wait = el("p.giHint", { role: "status" }, "Loading the map…");
        add(box, wait);
        add(frame, box);
        if (state.designing) { wait.textContent = "This part works when the app is open."; return; }
        const id = (w.useMapWidgetIds || [])[0];
        // A panel opened again finds what it drew, and draws it anew, not a second time.
        const once = (owner, make) => { const held = owner.instantGround || (owner.instantGround = {}); return held[kind] || (held[kind] = make(owner)); };
        const ground = isScene(id) ? whenScene(id).then(v => v && once(v, onView)) : mapOf(w).then(c => c && once(c, onMap));
        ground.then(g => {
          if (!g) { wait.textContent = "The map could not be shown."; return null; }
          wait.remove();
          return make(w, box, g);
        }).catch(e => { box.replaceChildren(el("p.giHint", { role: "status" }, t("Could not be drawn: {0}", String((e && e.message) || e)))); });
      };
    }
    let ids = 0;
    /** A labelled control: `options` make it a choice. */
    function labelled(label, input) { const id = `gt${++ids}`; input.id = id; return el("div.giField", {}, el("label", { for: id }, label), input); }
    const choice = (options, value) => { const s = el("select", {}, options.map(([v, name, own]) => el("option", { value: v, ...(own ? { translate: "no" } : {}) }, name))); s.value = value; return s; };
    const says = () => el("p.giHint", { role: "status" });
    /** What to press where: a button that starts and stops taking a place, Escape stopping it too, and one for the middle. */
    function placing(g, box, ask, tell) {
      const start = button("Choose a place", () => {
        if (start.getAttribute("aria-pressed") === "true") { stop(); tell.textContent = "Choosing a place is stopped."; return; }
        pressed(start, true);
        tell.textContent = "Press the map where you want it.";
        g.take(at => ask(at));
      });
      const stop = () => { g.stop(); pressed(start, false); };
      pressed(start, false);
      box.addEventListener("keydown", e => { if (e.key === "Escape" && start.getAttribute("aria-pressed") === "true") { e.stopPropagation(); stop(); tell.textContent = "Choosing a place is stopped."; } });
      const middle = button("Use the middle of the map", () => { const at = g.middle(); if (at) ask(at); });
      return { row: el("div.giRow", {}, start, middle), stop };
    }

    // ----------------------------------------------------------------------------------------------------- floors

    /** A value as SQL writes it. */
    const sql = v => (typeof v === "number" ? String(v) : `'${String(v).replace(/'/g, "''")}'`);
    tool("floors", async (w, box, g) => {
      const plan = I.floorsOf(g.document), here = g.layers();
      const held = p => (p ? here.find(l => l.id === String(p.layerId)) : null);
      const floored = here.map(l => ({ l, field: I.floorFieldOf(l.op, l.info) })).filter(x => x.field);
      const levels = held(plan && plan.level), facilities = held(plan && plan.facility), sites = held(plan && plan.site);
      if (!levels || !floored.length) { add(box, el("p.giHint", {}, "This map has no floors set.")); return; }
      const rows = async (l, p) => list((await Dash.api(`${l.url}/query`, { f: "json", where: l.own || "1=1", outFields: "*", returnGeometry: "true", outSR: "3857", resultRecordCount: "2000" })).features)
        .map(f => ({ a: f.attributes || {}, g: f.geometry, id: (f.attributes || {})[p.id] })).filter(r => r.id !== undefined && r.id !== null);
      const [allLevels, allFacilities, allSites] = await Promise.all([rows(levels, plan.level), facilities ? rows(facilities, plan.facility) : [], sites ? rows(sites, plan.site) : []]);
      const now = kept("floors", () => ({ site: "", facility: "", level: "" }));
      const tell = says(), body = el("div.giStack");
      add(box, body, tell);
      const named = (r, ...keys) => { for (const k of keys) if (k && r.a[k] !== undefined && r.a[k] !== null && r.a[k] !== "") return String(r.a[k]); return String(r.id); };
      const byName = (x, y) => x[1].localeCompare(y[1], document.documentElement.lang || undefined, { numeric: true });
      const apply = latest(async () => {
        const row = allLevels.find(r => String(r.id) === now.level), where = new Map();
        if (row) for (const { l, field } of floored) where.set(l.id, `(${field} = ${sql(row.id)} OR ${field} IS NULL)`);
        await g.filter(where);
        tell.textContent = row ? t("Floor shown: {0}.", `\u2068${named(row, plan.level.long, plan.level.short)}\u2069`) : t("Every floor is shown.");
      });
      const see = r => {
        const rings = r && r.g && r.g.rings;
        if (rings && rings.length) g.see(rings.flat().map(p => p.slice(0, 2)));
      };
      const draw = focus => {
        body.replaceChildren();
        if (allSites.length) {
          const s = choice([["", t("Every campus")], ...allSites.map(r => [String(r.id), named(r, plan.site.name), true]).sort(byName)], now.site);
          s.addEventListener("change", () => { Object.assign(now, { site: s.value, facility: "", level: "" }); see(allSites.find(r => String(r.id) === s.value)); draw("site"); apply(); });
          s.dataset.is = "site";
          add(body, labelled("Campus", s));
        }
        const within = allFacilities.filter(r => !now.site || String(r.a[plan.facility.site]) === now.site);
        if (within.length) {
          const s = choice([["", t("Every building")], ...within.map(r => [String(r.id), named(r, plan.facility.name), true]).sort(byName)], now.facility);
          s.addEventListener("change", () => {
            now.facility = s.value;
            see(allFacilities.find(r => String(r.id) === s.value));
            // A building opens on its ground floor, the level whose order is nearest zero, as ArcGIS's does.
            const its = levelsNow();
            now.level = s.value && its.length ? String(its.reduce((a, b) => (Math.abs(orderOf(b)) < Math.abs(orderOf(a)) ? b : a)).id) : "";
            draw("facility"); apply();
          });
          s.dataset.is = "facility";
          add(body, labelled("Building", s));
        }
        const its = levelsNow().sort((a, b) => orderOf(b) - orderOf(a));
        if (!its.length) return finish(focus);
        if (allFacilities.length && !now.facility) { add(body, el("p.giHint", {}, "Choose a building to see its floors one by one.")); return finish(focus); }
        add(body, el("div.giClasses", { role: "group", "aria-label": t("Floors") },
          [["", t("Every floor"), false], ...its.map(r => [String(r.id), named(r, plan.level.long, plan.level.short), true])].map(([id, name, own]) => {
            const b = button("", () => { now.level = id; draw(`level|${id}`); apply(); }, "button.giClass");
            b.append(own ? theirs("span", name) : name);
            b.dataset.is = `level|${id}`;
            pressed(b, now.level === id);
            return b;
          })));
        return finish(focus);
      };
      const finish = focus => { if (focus) box.querySelector(`[data-is="${CSS.escape(focus)}"]`)?.focus(); };
      const orderOf = r => { const v = [plan.level.order, plan.level.number].map(k => (k ? Number(r.a[k]) : NaN)).find(Number.isFinite); return v ?? 0; };
      const levelsNow = () => allLevels.filter(r => !now.facility || String(r.a[plan.level.facility]) === now.facility);
      draw();
      if (now.level) await apply(); else tell.textContent = "Every floor is shown.";
    });

    // -------------------------------------------------------------------------------------------------- magnifier

    tool("magnifier", async (w, box, g) => {
      const config = isObject((w.config || {}).magnifier) ? w.config.magnifier : {}, factor = Math.min(8, Math.max(1.5, Number(config.factor) || 2));
      const host = g.scene ? g.view.container : g.ctx.map.getTargetElement(), size = 170;
      const glass = el("canvas.giGlass", { "aria-hidden": "true", hidden: "" }), pen = glass.getContext("2d");
      const zoom = choice([["1.5", "1.5×"], ["2", "2×"], ["3", "3×"], ["4", "4×"], ["6", "6×"]], String([1.5, 2, 3, 4, 6].reduce((a, b) => (Math.abs(b - factor) < Math.abs(a - factor) ? b : a))));
      let at = null, on = false, drawing = 0;
      const paint = () => {
        drawing = 0;
        if (!on || !at || !glass.isConnected) return;
        const dpr = window.devicePixelRatio || 1, k = Number(zoom.value), r = host.getBoundingClientRect();
        if (glass.width !== Math.round(size * dpr)) glass.width = glass.height = Math.round(size * dpr);
        pen.setTransform(1, 0, 0, 1, 0, 0);
        pen.fillStyle = getComputedStyle(host).backgroundColor || "#ffffff";
        pen.fillRect(0, 0, glass.width, glass.height);
        const span = size / k;
        for (const c of host.querySelectorAll("canvas")) {
          if (c === glass || !c.width || !c.getClientRects().length) continue;
          const b = c.getBoundingClientRect(), sx = c.width / b.width, sy = c.height / b.height;
          pen.globalAlpha = Number(getComputedStyle(c.parentElement).opacity) * Number(getComputedStyle(c).opacity) || 1;
          try { pen.drawImage(c, (at[0] + r.left - b.left - span / 2) * sx, (at[1] + r.top - b.top - span / 2) * sy, span * sx, span * sy, 0, 0, glass.width, glass.height); } catch { /* a picture of another site is not ours to copy */ }
        }
        pen.globalAlpha = 1;
        const m = glass.width / 2, arm = 7 * dpr;
        for (const [colour, width] of [["#ffffff", 4], ["#14191f", 1.5]]) { pen.strokeStyle = colour; pen.lineWidth = width * dpr; pen.beginPath(); pen.moveTo(m - arm, m); pen.lineTo(m + arm, m); pen.moveTo(m, m - arm); pen.lineTo(m, m + arm); pen.stroke(); }
        glass.style.transform = `translate(${at[0] - size / 2}px, ${at[1] - size / 2}px)`;
      };
      const again = () => { if (!drawing) drawing = requestAnimationFrame(paint); };
      const show = () => { glass.hidden = !on; toggle.textContent = t(on ? "Turn the magnifier off" : "Turn the magnifier on"); again(); };
      const move = e => { const r = host.getBoundingClientRect(); at = [e.clientX - r.left, e.clientY - r.top]; again(); };
      const toggle = button("", () => { on = !on; if (on) at = [host.clientWidth / 2, host.clientHeight / 2]; show(); });
      host.querySelector(".giGlass")?.remove();
      host.append(glass);
      host.addEventListener("pointermove", move);
      zoom.addEventListener("change", again);
      if (g.scene) g.view.engine.scene.postRender.addEventListener(again); else g.ctx.map.on("postrender", again);
      // With the keyboard the arrows move it, from the button that turned it on.
      toggle.addEventListener("keydown", e => {
        const by = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[e.key];
        if (!by || !on) return;
        e.preventDefault();
        const step = e.shiftKey ? 40 : 12;
        at = [Math.min(host.clientWidth, Math.max(0, at[0] + by[0] * step)), Math.min(host.clientHeight, Math.max(0, at[1] + by[1] * step))];
        again();
      });
      add(box, toggle, labelled("Larger by", zoom), el("p.giHint", {}, "It follows the pointer. With the keyboard, the arrow keys move it while this button has the focus."));
      // It is on while its panel is: a glass over the map whose switch is out of sight cannot be put away.
      let seen = false;
      new ResizeObserver(() => {
        const now = box.isConnected && box.getClientRects().length > 0;
        if (now === seen) return;
        seen = on = now;
        at = [host.clientWidth / 2, host.clientHeight / 2];
        show();
      }).observe(box);
    });

    // ------------------------------------------------------------------------------------------- a ring round a place

    tool("buffer", async (w, box, g) => {
      const c = isObject((w.config || {}).buffer) ? w.config.buffer : {}, colour = /^#[0-9a-f]{6}$/i.test(c.colour || "") ? c.colour : "#b3261e";
      const now = kept("buffer", () => ({ at: null, far: Number(c.distance) > 0 ? Number(c.distance) : 1, unit: METRES[c.unit] ? c.unit : "kilometers" }));
      const tell = says(), found = el("ul.giFoundIn"), far = el("input", { type: "number", min: "0", step: "any", value: String(now.far) }), unit = choice(UNITS, now.unit);
      let turn = 0;
      const show = async (move = false) => {
        const mine = ++turn;
        if (!now.at) return;
        const metres = now.far * METRES[now.unit], [lon, lat] = degrees(now.at);
        const ring = circle([lon, lat], Math.min(metres, 5000000));
        const rgb = [1, 3, 5].map(i => parseInt(colour.slice(i, i + 2), 16));
        g.draw([{ kind: "area", at: ring, colour, fill: `rgba(${rgb.join(",")}, ${c.fill ?? 0.18})` }, { kind: "point", at: now.at, colour }]);
        if (move) g.see(ring);
        off(clear, false);
        const drawn = el("span", {}, t("Ring drawn: {0} around the place.", now.far.toLocaleString(document.documentElement.lang || undefined, { style: "unit", unit: { kilometers: "kilometer", meters: "meter", miles: "mile", feet: "foot" }[now.unit], maximumFractionDigits: 2 })));
        tell.replaceChildren(drawn);
        found.replaceChildren();
        const area = new ol.geom.Polygon([ring]);
        const counts = await Promise.all(g.layers().filter(l => l.visible && l.info.geometryType && l.url).map(async l => {
          try {
            const got = await Dash.api(`${l.url}/query`, { f: "json", where: l.own || "1=1", ...geometryInLayer(area, ol.proj.get("EPSG:3857"), l.info), spatialRel: "esriSpatialRelIntersects", returnCountOnly: "true" });
            return [l.title, got.count];
          } catch { return [l.title, null]; }
        }));
        if (mine !== turn) return;
        found.replaceChildren(...counts.map(([name, n]) => el("li", {}, theirs("span", name), Number.isFinite(n) ? el("b", { translate: "no" }, number(n)) : el("span", {}, "Not counted"))));
        found.setAttribute("aria-label", t("Features in the ring, by layer"));
        // The numbers are said as well as drawn: a list that fills under a sentence is silent.
        const n = counts.reduce((x, [, c]) => x + (Number.isFinite(c) ? c : 0), 0);
        if (counts.length) tell.append(" ", el("span", {}, n === 1 ? t("1 feature is in it.") : t("{0} features are in it.", number(n))));
      };
      const pick = placing(g, box, at => { now.at = at; pick.stop(); show(true); }, tell);
      const changed = () => { const n = Number(far.value); if (!(n > 0)) { turn++; g.draw([]); found.replaceChildren(); off(clear, !now.at); far.setAttribute("aria-invalid", "true"); tell.textContent = "Give a distance greater than zero."; return; } far.removeAttribute("aria-invalid"); Object.assign(now, { far: n, unit: unit.value }); show(true); };
      far.addEventListener("change", changed); unit.addEventListener("change", changed);
      const clear = button("Clear", () => { turn++; now.at = null; g.draw([]); found.replaceChildren(); off(clear, true); tell.textContent = "Cleared."; });
      off(clear, !now.at);
      add(box, el("div.giRange", {}, labelled("Distance", far), labelled("Unit", unit)), pick.row, tell, found, clear);
      if (now.at) await show();
    });

    // ------------------------------------------------------------------------------------------- pictures of a place

    tool("pictures", async (w, box, g) => {
      const O = window.GraticulaOriented, own = l => (((l.info || {}).orientedImageryInfo || {}).orientedImageryProperties || l.op.orientedImageryProperties ? { ...((l.info.orientedImageryInfo || {}).orientedImageryProperties || {}), ...(l.op.orientedImageryProperties || {}) } : null);
      const layers = g.layers().map(l => ({ ...l, properties: own(l) })).filter(l => l.properties);
      if (!layers.length || !O || !window.GraticulaOrientedViewer) { add(box, el("p.giHint", {}, "This map has no layer of oriented imagery.")); return; }
      const json = async (url, o = {}) => {
        const mine = new URL(url, location.href).origin === location.origin;
        const r = await fetch(url, { ...o, headers: { ...(o.headers || {}), ...(mine && token() ? { Authorization: `Bearer ${token()}` } : {}) }, credentials: mine ? "same-origin" : "omit" });
        const said = await r.json().catch(() => null);
        if (!r.ok || !said || said.error) throw new Error((said && said.error && said.error.message) || String(r.status));
        return said;
      };
      const read = window.GraticulaOrientedSource.reader({ t, json, token });
      let layer = layers[layers.length - 1], viewer = null, turn = 0, cameras = [];
      const heights = new Map(), tell = says(), picture = el("div.giPictures", { hidden: "" });
      const of = () => ({ url: layer.url, info: layer.info, properties: layer.properties });
      const draw = () => {
        const cam = viewer && viewer.cam, ring = viewer && viewer.outline();
        g.draw([...(ring ? [{ kind: "area", at: ring, colour: "#d0021b", fill: "rgba(208, 2, 27, .14)" }] : []), ...(cam ? [{ kind: "point", at: [cam.x, cam.y], colour: "#d0021b" }] : [])]);
      };
      const shut = () => { if (viewer) viewer.end(); viewer = null; picture.hidden = true; picture.replaceChildren(); picture.className = "giPictures"; draw(); };
      const open = () => {
        picture.hidden = false;
        return window.GraticulaOrientedViewer.create(picture, {
          t, picture: (cam, what, progress) => read.picture(of(), cam, what, what === "video" ? progress : null), small: cam => read.picture(of(), cam, "image", null, true),
          heights: async cam => { if (!heights.has(cam.id)) heights.set(cam.id, await read.heights(of(), cam)); return heights.get(cam.id); },
          depth: cam => read.depth(of(), cam), opened: draw, filmed: draw, moved: () => requestAnimationFrame(() => { if (viewer) { draw(); viewer.drawWays(); } }), measured: () => {},
          wide: on => { picture.classList.toggle("large", on); window.dispatchEvent(new Event("resize")); },
          close: () => { shut(); tell.textContent = "The picture is closed."; pick.row.firstElementChild.focus(); },
        });
      };
      const ask = async at => {
        const mine = ++turn;
        tell.textContent = "Looking for pictures…";
        try { cameras = (await read.cameras(of(), { where: layer.own || "1=1", place: at })).cameras; }
        catch (e) { if (mine === turn) tell.textContent = t("The pictures could not be read: {0}", t(e.message || String(e))); return; }
        if (mine !== turn) return;
        const found = O.showing(cameras, at[0], at[1], layer.properties);
        if (!found.length) { shut(); g.draw([{ kind: "point", at, colour: "#d0021b" }]); tell.textContent = "No picture of this layer shows that place."; return; }
        tell.textContent = found.length === 1 ? t("1 picture shows this place.") : t("{0} pictures show this place.", number(found.length));
        if (!viewer) viewer = open();
        viewer.set(cameras, layer.properties);
        viewer.ask(at);
        await viewer.open(viewer.found[0].cam);
      };
      const pick = placing(g, box, ask, tell);
      if (layers.length > 1) {
        const s = choice(layers.map((l, i) => [String(i), l.title, true]), String(layers.length - 1));
        s.addEventListener("change", () => { layer = layers[Number(s.value)]; heights.clear(); shut(); tell.textContent = "Choose a place to see its pictures."; });
        add(box, labelled("Images from", s));
      }
      add(box, pick.row, tell, picture);
      tell.textContent = "Choose a place to see its pictures.";
    });

    // ----------------------------------------------------------------------------------------------- only in a scene

    tool("spin", async (w, box, g) => {
      if (!g.scene) { add(box, el("p.giHint", {}, "This part works on a 3D scene.")); return; }
      const C = window.Graticula.scene.engine(), camera = g.view.engine.camera, scene = g.view.engine.scene, still = calm();
      let on = false, last = 0, was = null, pivot = null;
      /** The turn itself: far out the globe under the camera, near the ground the camera round the place it looks at. */
      const turn = by => {
        if (!pivot) { camera.rotate(C.Cartesian3.UNIT_Z, -by); return; }
        camera.lookAtTransform(pivot);
        camera.rotate(C.Cartesian3.UNIT_Z, -by);
        camera.lookAtTransform(C.Matrix4.IDENTITY);
      };
      const step = () => {
        if (!box.isConnected && on) { set(false); return; }
        const now = performance.now();
        // Less motion asked for: a step of 15 degrees every two seconds, not a turn that never rests.
        if (still) { if (now - last >= 2000) { last = now; turn(15 * RAD); } }
        else { turn(Math.min(0.1, (now - last) / 1000) * 4 * RAD); last = now; }
        scene.requestRender();
      };
      const set = want => {
        if (want) {
          if (!was) was = { destination: camera.positionWC.clone(), orientation: { direction: camera.directionWC.clone(), up: camera.upWC.clone() } };
          const c = camera.positionCartographic.height < 3000000 ? g.view.center : null;
          pivot = c && Number.isFinite(c.longitude) ? C.Transforms.eastNorthUpToFixedFrame(C.Cartesian3.fromDegrees(c.longitude, c.latitude, Number.isFinite(c.z) ? c.z : 0)) : null;
          off(back, false);
        }
        on = want; last = performance.now();
        if (on) { scene.preRender.addEventListener(step); scene.requestRender(); if (still) beat = setInterval(() => scene.requestRender(), 500); } else { scene.preRender.removeEventListener(step); clearInterval(beat); }
        go.textContent = t(on ? "Stop the globe" : "Turn the globe");
      };
      let beat = 0;
      const go = button("", () => set(!on)), back = button("Back to where it was", () => { set(false); if (was) camera.flyTo({ ...was, duration: still ? 0 : 1 }); was = null; off(back, true); });
      off(back, true);
      set(false);
      add(box, el("div.giRow", {}, go, back), el("p.giHint", {}, "The globe turns until you stop it or take hold of the scene. Near the ground, the view goes round the place you are looking at."));
      scene.canvas.addEventListener("pointerdown", () => { if (on) set(false); });
    });

    tool("viewshed", async (w, box, g) => {
      const Analysis = g.scene && window.Graticula.scene.analyses && window.Graticula.scene.analyses.viewshed;
      if (!Analysis) { add(box, el("p.giHint", {}, "This part works on a 3D scene.")); return; }
      const analysis = new Analysis({ view: g.view }), tell = says(), controls = el("div");
      g.view.analyses.add(analysis);
      // It goes on placing until Done: what stands so far can be cleared, and is said, after each.
      const compute = analysis.compute.bind(analysis);
      analysis.compute = async (...a) => { await compute(...a); off(clear, false); tell.textContent = t("Viewsheds in the scene: {0}.", number(analysis.count)); };
      let run = null;
      const stop = () => { if (run) run.abort(); run = null; start.hidden = false; done.hidden = true; };
      const start = button("New viewshed", async () => {
        stop();
        const mine = run = new AbortController();
        start.hidden = true; done.hidden = false; done.focus();
        tell.textContent = "Press where an observer stands, then where they look.";
        let bad = "";
        try { await analysis.place({ signal: mine.signal, controls, say: words => { tell.textContent = words; } }); }
        catch (e) { if (!e || e.name !== "AbortError") bad = t("It could not be placed: {0}", String((e && e.message) || e)); }
        const back = document.activeElement === done || document.activeElement === document.body;
        if (run === mine) stop();
        off(clear, !analysis.count);
        tell.textContent = bad || (analysis.count ? t("Viewsheds in the scene: {0}.", number(analysis.count)) : t("Cancelled."));
        if (back) start.focus();
      });
      const done = button("Done", () => { stop(); start.focus(); }), clear = button("Clear", () => { stop(); analysis.clear(); off(clear, true); tell.textContent = "Cleared."; start.focus(); });
      done.hidden = true;
      off(clear, true);
      add(box, el("p.giHint", {}, "What an observer can see is green, what is hidden from them is red."), el("div.giRow", {}, start, done, clear), controls, tell);
    });

    // ------------------------------------------------------------------------------------------------- languages

    DRAW["graticula/languages"] = (w, frame) => {
      const { main, now, all, choose } = language();
      const box = el("div.giBox.gi-languages", { role: "group", "aria-label": D.stripTags(w.label || "") || t("Language") });
      add(box, el("div.giClasses", {}, all.map(l => {
        const b = button("", () => { if (l.value !== (now || main)) choose(l.value, w.id); }, "button.giClass");
        b.append(theirs("span", l.label, { lang: l.value }));
        pressed(b, l.value === (now || main));
        return b;
      })));
      add(frame, box);
    };
  }

  window.GraticulaInstantTools = { install };
})();
