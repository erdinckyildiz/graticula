/*
  ArcGIS's multilayer symbols (CIM) drawn on a 2D map: their symbol layers in their own order, markers placed along a
  line, and what moves — ADR-373.

  From the public CIM specification (github.com/Esri/cim-spec) and the web map specification's CIMSymbolReference: the
  first symbol layer is the top one; sizes, widths, offsets and dashes are points; a vector marker is as high as its
  `size` when its graphics are fitted to its frame; angles turn counter-clockwise unless `rotateClockwise`.

  The half above *drawing* computes places, phases and edits, and is tested without a canvas. One global, GraticulaCim,
  because Studio's classic scripts share one namespace. esri-symbols.js calls `styles` for a CIMSymbolReference, so every
  page that draws ArcGIS symbols draws these; `animate(map)` is what makes a map move them.
*/
(function (root) {
  "use strict";

  const PX = 4 / 3;                   // a point, in CSS pixels
  const MOST_MARKS = 400;             // marks one line may carry, so a line round a country does not hold the page
  const LEAST_STEP = 2;               // px between two of them, whatever a document says
  const FRAME = 1000 / 30;            // moving symbols are drawn thirty times a second

  const num = (value, otherwise) => (value !== null && value !== "" && Number.isFinite(Number(value)) ? Number(value) : otherwise);
  const copy = value => JSON.parse(JSON.stringify(value));

  const isCim = symbol => !!symbol && (symbol.type === "CIMSymbolReference" || /^CIM(Point|Line|Polygon)Symbol$/.test(symbol.type || ""));

  /** The symbol inside a reference, or the symbol itself. */
  const inner = ref => (ref && ref.type === "CIMSymbolReference" ? ref.symbol : ref) || {};

  const layersOf = ref => (Array.isArray(inner(ref).symbolLayers) ? inner(ref).symbolLayers.filter(l => l && typeof l === "object") : []);

  const DRAWN = /^CIM(SolidStroke|SolidFill|HatchFill|VectorMarker|PictureMarker)$/;

  // --------------------------------------------------------------------------------------------------- colours

  /** A CIM colour — an array of 0–255, or a CIMRGBColor and its kin with values and an alpha of 100 — as [r,g,b,a 0–1]. */
  function rgba(colour) {
    if (Array.isArray(colour) && colour.length >= 3) return [colour[0], colour[1], colour[2], num(colour[3], 255) / 255];
    const v = colour && colour.values;
    if (!Array.isArray(v)) return null;
    if (colour.type === "CIMRGBColor") return [v[0], v[1], v[2], num(v[3], 100) / 100];
    if (colour.type === "CIMGrayColor") return [v[0], v[0], v[0], num(v[1], 100) / 100];
    if (colour.type === "CIMCMYKColor") {
      const part = i => Math.round(255 * (1 - v[i] / 100) * (1 - v[3] / 100));
      return [part(0), part(1), part(2), num(v[4], 100) / 100];
    }
    if (colour.type === "CIMHSVColor") {
      const s = v[1] / 100, x = v[2] / 100;
      const part = n => { const k = (n + v[0] / 60) % 6; return Math.round(255 * (x - x * s * Math.max(0, Math.min(k, 4 - k, 1)))); };
      return [part(5), part(3), part(1), num(v[3], 100) / 100];
    }
    return null;
  }

  const css = (c, alpha = 1) => `rgba(${c[0]}, ${c[1]}, ${c[2]}, ${Math.round(c[3] * alpha * 1000) / 1000})`;

  const hex = c => `#${c.slice(0, 3).map(n => Math.max(0, Math.min(255, Math.round(n))).toString(16).padStart(2, "0")).join("")}`;

  const fromHex = text => [1, 3, 5].map(i => parseInt(text.slice(i, i + 2), 16));

  /** What a symbol layer paints with: its own colour, or that of the largest part of its marker. */
  function colourOfLayer(layer) {
    if (!layer) return null;
    if (/^CIMSolid(Stroke|Fill)$/.test(layer.type)) return rgba(layer.color);
    if (layer.type === "CIMHatchFill") return colourOf({ type: "CIMLineSymbol", ...(layer.lineSymbol || {}) });
    if (layer.type === "CIMVectorMarker") {
      for (const graphic of layer.markerGraphics || []) {
        const parts = layersOf(graphic.symbol);
        const found = colourOfLayer(parts.find(p => p.type === "CIMSolidFill") || parts[0]);
        if (found) return found;
      }
    }
    return null;
  }

  /** The colour a symbol is known by: that of its first unlocked layer that draws, else of the first that does. */
  function colourOf(ref) {
    const drawn = layersOf(ref).filter(l => l.enable !== false && colourOfLayer(l) && colourOfLayer(l)[3] > 0);
    // A fill is what a polygon is known by, and the line round it is not.
    const free = drawn.filter(l => !l.colorLocked);
    const pool = free.length ? free : drawn;
    return colourOfLayer(pool.find(l => l.type === "CIMSolidFill") || pool[0]);
  }

  /** Gives one symbol layer another colour, keeping how opaque it is. */
  function paint(layer, rgb) {
    const set = old => { const was = rgba(old); return [rgb[0], rgb[1], rgb[2], Math.round((was ? was[3] : 1) * 255)]; };
    if (/^CIMSolid(Stroke|Fill)$/.test(layer.type)) layer.color = set(layer.color);
    else if (layer.type === "CIMHatchFill") for (const part of layersOf(layer.lineSymbol)) paint(part, rgb);
    else if (layer.type === "CIMVectorMarker") {
      for (const graphic of layer.markerGraphics || []) {
        const parts = layersOf(graphic.symbol);
        const fills = parts.filter(p => p.type === "CIMSolidFill");
        // The outline of a mark keeps its colour: it is what separates the mark from what is under it.
        for (const part of fills.length ? fills : parts) if (!part.colorLocked) paint(part, rgb);
        if (graphic.symbol && graphic.symbol.type === "CIMTextSymbol" && graphic.symbol.symbol) for (const p of layersOf(graphic.symbol.symbol)) paint(p, rgb);
      }
    }
    return layer;
  }

  /**
   * A copy of a symbol in another colour. <b>A locked layer keeps its own</b>, which is what the lock is for: a road's
   * casing stays dark while its core takes the class's colour.
   */
  function tint(ref, colour) {
    const out = copy(ref);
    const rgb = Array.isArray(colour) ? colour : fromHex(colour);
    for (const layer of layersOf(out)) if (!layer.colorLocked) paint(layer, rgb);
    return out;
  }

  // ------------------------------------------------------------------------------------------- places on a line

  /** A path with the length up to each vertex. */
  function measure(path) {
    const at = [0];
    for (let i = 1; i < path.length; i += 1) at.push(at[i - 1] + Math.hypot(path[i][0] - path[i - 1][0], path[i][1] - path[i - 1][1]));
    return { path, at, length: at[at.length - 1] };
  }

  /** The place a distance along a measured path, and the way the path goes there. */
  function placeAt(line, distance) {
    const d = Math.max(0, Math.min(line.length, distance));
    let lo = 0, hi = line.at.length - 1;
    while (hi - lo > 1) { const mid = (lo + hi) >> 1; if (line.at[mid] <= d) lo = mid; else hi = mid; }
    // Of vertices that lie on each other, the pair that has a direction.
    while (hi < line.at.length - 1 && line.at[hi] === line.at[lo]) hi += 1;
    const a = line.path[lo], b = line.path[hi], span = line.at[hi] - line.at[lo];
    const t = span > 0 ? (d - line.at[lo]) / span : 0;
    return [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, Math.atan2(b[1] - a[1], b[0] - a[0])];
  }

  /**
   * Where a marker placement puts its marks on one path, as distances along it.
   * `scale` is pixels a point.
   */
  function distances(placement, line, scale) {
    const p = placement || {}, type = p.type || "CIMMarkerPlacementOnLine";
    const start = num(p.offsetAlongLine, 0) * scale, L = line.length;
    if (!(L > 0)) return [];
    if (/AlongLine/.test(type)) {
      const template = (Array.isArray(p.placementTemplate) && p.placementTemplate.length ? p.placementTemplate : [num(p.averageStep, 20)]).map(s => Math.max(0, num(s, 0)) * scale);
      const round = template.reduce((sum, s) => sum + s, 0);
      if (!(round > 0)) return [];
      const step = Math.max(1, (LEAST_STEP * template.length) / round, (L / round) * template.length / MOST_MARKS);
      const out = [];
      let d = start;
      if (p.endings === "WithHalfGap") d += (template[0] * step) / 2;
      else if (p.endings === "WithFullGap") d += template[0] * step;
      let stretch = 1;
      if (p.endings && p.endings !== "NoConstraint" && template.length === 1) {
        // The step gives way, so that both ends are alike.
        const gaps = { WithMarkers: 0, WithHalfGap: 1, WithFullGap: 2 }[p.endings] ?? 0;
        const whole = Math.max(1, Math.round(L / (round * step)));
        stretch = L / (whole * round * step);
        d = start + (gaps * round * step * stretch) / 2;
      }
      for (let i = 0; d <= L + 1e-6 && out.length < MOST_MARKS; i += 1) {
        if (d >= 0) out.push(Math.min(d, L));
        d += template[i % template.length] * step * stretch;
      }
      return out;
    }
    if (/AtRatioPositions/.test(type)) {
      const from = num(p.beginPosition, 0) * scale, to = L - num(p.endPosition, 0) * scale;
      return (p.positionArray || [0.5]).map(r => from + (to - from) * num(r, 0)).filter(d => d >= 0 && d <= L).slice(0, MOST_MARKS);
    }
    if (/AtExtremities/.test(type)) {
      const which = p.extremityPlacement || "Both";
      return [...(which !== "JustEnd" && which !== "None" ? [start] : []), ...(which !== "JustBegin" && which !== "None" ? [L - start] : [])].filter(d => d >= 0 && d <= L);
    }
    if (/OnVertices/.test(type)) {
      const last = line.at.length - 1;
      return line.at.filter((_, i) => (i === 0 || i === last ? p.placeOnEndPoints !== false : p.placeOnRegularVertices !== false)).slice(0, MOST_MARKS);
    }
    const from = p.relativeTo || "LineMiddle";
    if (from === "SegmentMidpoint") return line.at.slice(1).map((d, i) => (d + line.at[i]) / 2 + num(p.startPointOffset, 0) * scale).filter(d => d >= 0 && d <= L).slice(0, MOST_MARKS);
    const at = from === "LineBeginning" ? 0 : from === "LineEnd" ? L : L / 2;
    return [at + num(p.startPointOffset, 0) * scale].filter(d => d >= 0 && d <= L);
  }

  // ------------------------------------------------------------------------------------------------- what moves

  const EASE = {
    Linear: t => t, EaseIn: t => t * t * t, EaseOut: t => 1 - (1 - t) ** 3,
    EaseInOut: t => (t < 0.5 ? 4 * t * t * t : 1 - (2 - 2 * t) ** 3 / 2),
  };

  /** How far an animation is, 0 to 1, `t` seconds after the map began; `seed` is 0 to 1 and belongs to the feature. */
  function phase(props, t, seed = 0) {
    const p = props || {};
    if (p.playAnimation === false) return 0;
    const length = Math.max(0.05, num(p.duration, 3)), rest = Math.max(0, num(p.repeatDelay, 0));
    const both = p.repeatType === "Oscillate";
    const round = (length + rest) * (both ? 2 : 1);
    let at = t - num(p.startTimeOffset, 0) + (p.randomizeStartTime ? seed * round : 0);
    if (at < 0) return 0;
    if (p.repeatType === "None") { if (at >= length) return 1; } else at %= round;
    const back = both && at >= length + rest;
    const part = Math.min(1, (back ? at - length - rest : at) / length);
    return (EASE[p.easing] || EASE.Linear)(back ? 1 - part : part);
  }

  const animationsOf = layer => (Array.isArray(layer && layer.animations) ? layer.animations : [])
    .filter(a => a && /^CIMSymbolAnimation/.test(a.type || "") && (a.animatedSymbolProperties || {}).playAnimation !== false);

  /** How far each mark has gone along its line, in pixels. */
  function travelled(layer, line, t, seed, scale) {
    const move = animationsOf(layer).find(a => a.type === "CIMSymbolAnimationMoveAlongLine");
    if (!move || t === null) return 0;
    const props = move.animatedSymbolProperties || {};
    if (move.movementType === "Speed") return Math.max(0, t + (props.randomizeStartTime ? seed * num(props.duration, 3) : 0)) * num(move.speed, 20) * scale;
    return phase(props, t, seed) * (num(move.distanceAlong, 100) / 100) * line.length;
  }

  /** Where the marks are at a moment: those that pass the end start again. */
  function moved(places, by, line) {
    if (!by) return places;
    return places.map(d => { const at = d + by; return at <= line.length ? at : at % line.length; });
  }

  /** What an animation makes of a layer's look at a moment: a scale, a turn, a shift, an opacity and a colour mix. */
  function look(layer, t, seed) {
    const out = { scale: 1, turn: 0, x: 0, y: 0, alpha: 1, to: null, mix: 0 };
    if (t === null) return out;
    for (const a of animationsOf(layer)) {
      const at = phase(a.animatedSymbolProperties, t, seed);
      if (a.type === "CIMSymbolAnimationScale") out.scale *= 1 + (num(a.scaleFactor, 1) - 1) * at;
      else if (a.type === "CIMSymbolAnimationSize" && num(layer.size, 0) > 0) out.scale *= 1 + (num(a.toSize, layer.size) / layer.size - 1) * at;
      else if (a.type === "CIMSymbolAnimationRotation") out.turn += (a.clockwise === false ? -1 : 1) * num(a.toRotation, 0) * at;
      else if (a.type === "CIMSymbolAnimationOffset") { out.x += num(a.offsetX, 0) * at; out.y += num(a.offsetY, 0) * at; }
      else if (a.type === "CIMSymbolAnimationTransparency") out.alpha *= 1 - (num(a.toTransparency, 0) / 100) * at;
      else if (a.type === "CIMSymbolAnimationColor") { out.to = rgba(a.toColor); out.mix = at; }
    }
    return out;
  }

  const moves = ref => layersOf(ref).some(l => l.enable !== false && animationsOf(l).length > 0);

  // --------------------------------------------------------------------------------------------------- editing

  /** Puts a symbol layer one place up (-1) or down (1) in the drawing order; says whether it went. */
  function reorder(ref, index, by) {
    const list = inner(ref).symbolLayers || [], to = index + by;
    if (!list[index] || to < 0 || to >= list.length) return false;
    [list[index], list[to]] = [list[to], list[index]];
    return true;
  }

  const stroke = (rgb, width, more = {}) => ({ type: "CIMSolidStroke", enable: true, capStyle: "Round", joinStyle: "Round", miterLimit: 10, width, color: [...rgb, 255], ...more });
  const fill = (rgb, alpha = 255, more = {}) => ({ type: "CIMSolidFill", enable: true, color: [...rgb, alpha], ...more });
  const circle = r => { const ring = []; for (let i = 0; i <= 32; i += 1) ring.push([Math.round(Math.cos(i * Math.PI / 16) * r * 1000) / 1000, Math.round(Math.sin(i * Math.PI / 16) * r * 1000) / 1000]); return { rings: [ring] }; };
  const SHAPES = {
    circle: () => circle(5),
    arrow: () => ({ rings: [[[5, 0], [-4, 4.5], [-2, 0], [-4, -4.5], [5, 0]]] }),
    square: () => ({ rings: [[[-4, -4], [-4, 4], [4, 4], [4, -4], [-4, -4]]] }),
    diamond: () => ({ rings: [[[0, 5], [5, 0], [0, -5], [-5, 0], [0, 5]]] }),
    triangle: () => ({ rings: [[[0, 5], [5, -4], [-5, -4], [0, 5]]] }),
  };

  function marker(shape, rgb, size, more = {}) {
    return { type: "CIMVectorMarker", enable: true, anchorPointUnits: "Relative", dominantSizeAxis3D: "Y", size, billboardMode3D: "FaceNearPlane",
      frame: { xmin: -5, ymin: -5, xmax: 5, ymax: 5 }, scaleSymbolsProportionally: true, respectFrame: true, ...more,
      markerGraphics: [{ type: "CIMMarkerGraphic", geometry: (SHAPES[shape] || SHAPES.circle)(),
        symbol: { type: "CIMPolygonSymbol", symbolLayers: [stroke([255, 255, 255], 0.75, { colorLocked: true }), fill(rgb)] } }] };
  }

  const along = (step, more = {}) => ({ type: "CIMMarkerPlacementAlongLineSameSize", placePerPart: true, angleToLine: true, controlPointPlacement: "NoConstraint", endings: "WithHalfGap", placementTemplate: [step], ...more });

  /** An animation that carries a layer's marks along the line, `speed` points a second. */
  const travel = speed => ({ type: "CIMSymbolAnimationMoveAlongLine", movementType: "Speed", speed, continuous: true,
    animatedSymbolProperties: { type: "CIMAnimatedSymbolProperties", playAnimation: true, duration: 3, repeatType: "Loop", repeatDelay: 0, randomizeStartTime: false, startTimeOffset: 0, easing: "Linear" } });

  /** An animation that grows a mark and lets it fade. */
  const swell = (scaleFactor, duration) => [
    { type: "CIMSymbolAnimationScale", scaleFactor, animatedSymbolProperties: { type: "CIMAnimatedSymbolProperties", playAnimation: true, duration, repeatType: "Loop", repeatDelay: 0, randomizeStartTime: false, startTimeOffset: 0, easing: "Linear" } },
    { type: "CIMSymbolAnimationTransparency", toTransparency: 100, animatedSymbolProperties: { type: "CIMAnimatedSymbolProperties", playAnimation: true, duration, repeatType: "Loop", repeatDelay: 0, randomizeStartTime: false, startTimeOffset: 0, easing: "Linear" } }];

  /** A copy whose largest mark, or widest line, is `size` points: what a size by value makes of a symbol. */
  function resize(ref, size) {
    const out = copy(ref), list = layersOf(out), of = l => num(l.size ?? l.width, 0);
    const most = Math.max(0, ...list.map(of));
    if (!(most > 0) || !(size > 0)) return out;
    for (const layer of list) for (const name of ["size", "width", "offsetX", "offsetY"]) if (num(layer[name], 0)) layer[name] = Math.round((layer[name] * size / most) * 100) / 100;
    return out;
  }

  const reference = (kind, symbolLayers) => ({ type: "CIMSymbolReference", symbol: { type: `CIM${kind}Symbol`, symbolLayers } });

  const DARK = [45, 55, 65], WHITE = [255, 255, 255];

  /** The symbols to start from, for each kind of geometry. The first layer is the top one. */
  const PRESETS = {
    line: {
      casing: { label: "Road with an edge", make: (c, w) => reference("Line", [stroke(c, w), stroke(DARK, w + 2, { colorLocked: true })]) },
      dashed: { label: "Dashes on a solid line", make: (c, w) => reference("Line", [
        stroke(WHITE, Math.max(0.75, w / 3), { colorLocked: true, capStyle: "Butt", effects: [{ type: "CIMGeometricEffectDashes", dashTemplate: [8, 8], lineDashEnding: "NoConstraint" }] }), stroke(c, w)]) },
      arrows: { label: "Arrows along the line", make: (c, w) => reference("Line", [marker("arrow", c, Math.max(8, w * 3), { markerPlacement: along(40) }), stroke(c, w)]) },
      flow: { label: "Moving arrows", make: (c, w) => reference("Line", [marker("arrow", c, Math.max(8, w * 3), { markerPlacement: along(40), animations: [travel(20)] }), stroke(c, w)]) },
      dots: { label: "Moving dots", make: (c, w) => reference("Line", [marker("circle", c, Math.max(6, w * 2.5), { markerPlacement: along(30), animations: [travel(30)] }), stroke(c, w)]) },
      vehicle: { label: "One mark that travels the line", make: (c, w) => reference("Line", [marker("arrow", c, Math.max(14, w * 4), {
        markerPlacement: { type: "CIMMarkerPlacementAtExtremities", extremityPlacement: "JustBegin", angleToLine: true, offsetAlongLine: 0 },
        animations: [{ type: "CIMSymbolAnimationMoveAlongLine", movementType: "Distance", distanceAlong: 100, animatedSymbolProperties: { ...travel(1).animatedSymbolProperties, duration: 10, repeatDelay: 1 } }] }), stroke(c, w)]) },
    },
    point: {
      ringed: { label: "Mark in a ring", make: (c, s) => reference("Point", [marker("circle", c, s), marker("circle", WHITE, s * 1.7, { colorLocked: true }), marker("circle", c, s * 2.1)]) },
      square: { label: "Square", make: (c, s) => reference("Point", [marker("square", c, s)]) },
      triangle: { label: "Triangle", make: (c, s) => reference("Point", [marker("triangle", c, s)]) },
      diamond: { label: "Diamond", make: (c, s) => reference("Point", [marker("diamond", c, s)]) },
      pulse: { label: "Pulse", make: (c, s) => reference("Point", [marker("circle", c, s), { ...marker("circle", c, s), animations: swell(3, 2) }]) },
    },
    polygon: {
      framed: { label: "Fill in a double edge", make: (c, w) => reference("Polygon", [stroke(WHITE, w, { colorLocked: true }), stroke(c, w * 3), fill(c, 120)]) },
      hatched: { label: "Hatched", make: (c, w) => reference("Polygon", [stroke(c, w), { type: "CIMHatchFill", enable: true, rotation: 45, separation: 6, lineSymbol: { type: "CIMLineSymbol", symbolLayers: [stroke(c, 1, { capStyle: "Butt" })] } }]) },
      dotted: { label: "Dotted", make: (c, w) => reference("Polygon", [stroke(c, w), { ...marker("circle", c, 3), markerPlacement: { type: "CIMMarkerPlacementInsidePolygon", gridType: "Fixed", stepX: 9, stepY: 9, shiftOddRows: true } }, fill(c, 40)]) },
    },
  };

  const kindOf = geometryType => (/point/i.test(geometryType || "") ? "point" : /line/i.test(geometryType || "") ? "line" : "polygon");

  /** A new symbol layer of a kind a symbol may have, with the colour the symbol is known by. */
  function newLayer(kind, what, rgb) {
    if (what === "stroke") return stroke(rgb, 1.5);
    if (what === "fill") return fill(rgb, 150);
    return marker(kind === "line" ? "arrow" : "circle", rgb, 10, kind === "line" ? { markerPlacement: along(40) }
      : kind === "polygon" ? { markerPlacement: { type: "CIMMarkerPlacementInsidePolygon", gridType: "Fixed", stepX: 16, stepY: 16, shiftOddRows: true } } : {});
  }

  // --------------------------------------------------------------------------------------------------- drawing

  /** A curve ring — ArcGIS's `curveRings`: points, `c` arcs through a point and `b` Béziers — as plain points. */
  function flat(ring) {
    const out = [];
    for (const step of ring || []) {
      if (Array.isArray(step)) { out.push(step); continue; }
      const from = out[out.length - 1];
      if (!step || !from) continue;
      if (Array.isArray(step.c)) {
        const [end, mid] = step.c;
        const d = 2 * (from[0] * (mid[1] - end[1]) + mid[0] * (end[1] - from[1]) + end[0] * (from[1] - mid[1]));
        if (Math.abs(d) < 1e-9) { out.push(end); continue; }
        const q = p => p[0] * p[0] + p[1] * p[1];
        const cx = (q(from) * (mid[1] - end[1]) + q(mid) * (end[1] - from[1]) + q(end) * (from[1] - mid[1])) / d;
        const cy = (q(from) * (end[0] - mid[0]) + q(mid) * (from[0] - end[0]) + q(end) * (mid[0] - from[0])) / d;
        const r = Math.hypot(from[0] - cx, from[1] - cy), a0 = Math.atan2(from[1] - cy, from[0] - cx);
        const way = (mid[0] - from[0]) * (end[1] - mid[1]) - (mid[1] - from[1]) * (end[0] - mid[0]) > 0 ? 1 : -1;
        let sweep = (Math.atan2(end[1] - cy, end[0] - cx) - a0) * way;
        if (sweep <= 1e-9) sweep += Math.PI * 2;
        for (let i = 1; i < 24; i += 1) out.push([cx + r * Math.cos(a0 + way * sweep * i / 24), cy + r * Math.sin(a0 + way * sweep * i / 24)]);
        out.push(end);
      } else if (Array.isArray(step.b)) {
        const [end, c1, c2] = step.b;
        for (let i = 1; i <= 16; i += 1) {
          const t = i / 16, u = 1 - t;
          out.push([0, 1].map(k => u * u * u * from[k] + 3 * u * u * t * c1[k] + 3 * u * t * t * c2[k] + t * t * t * end[k]));
        }
      }
    }
    return out;
  }

  /** A line moved sideways, to the left of its way when positive, as CIM's offset effect does. */
  function beside(path, by) {
    if (!by || path.length < 2) return path;
    const normals = [];
    for (let i = 1; i < path.length; i += 1) {
      const dx = path[i][0] - path[i - 1][0], dy = path[i][1] - path[i - 1][1], l = Math.hypot(dx, dy) || 1;
      normals.push([dy / l, -dx / l]);
    }
    return path.map((p, i) => {
      const a = normals[Math.max(0, i - 1)], b = normals[Math.min(normals.length - 1, i)];
      const x = a[0] + b[0], y = a[1] + b[1], s = Math.max(0.5, (x * x + y * y) / 2);
      return [p[0] + (x / s) * by, p[1] + (y / s) * by];
    });
  }

  const pictures = new Map();
  const MOST_PICTURES = 200;

  /** A picture marker's image, once it has loaded; only one that the document carries, never one fetched from elsewhere. */
  function picture(url) {
    if (!/^data:image\/(png|jpeg|gif|webp|svg\+xml)[;,]/i.test(String(url || "")) || typeof Image === "undefined") return null;
    let image = pictures.get(url);
    if (!image) {
      if (pictures.size >= MOST_PICTURES) pictures.delete(pictures.keys().next().value);
      image = new Image();
      image.onload = () => { for (const map of maps.keys()) map.render(); };
      image.src = url;
      pictures.set(url, image);
    }
    return image.complete && image.naturalWidth ? image : null;
  }

  const trace = (ctx, paths, close) => {
    ctx.beginPath();
    for (const path of paths) {
      path.forEach((p, i) => (i ? ctx.lineTo(p[0], p[1]) : ctx.moveTo(p[0], p[1])));
      if (close) ctx.closePath();
    }
  };

  const mixed = (c, l) => {
    if (!c) return null;
    const to = l.to && l.mix > 0 ? c.map((v, i) => v + (l.to[i] - v) * l.mix) : c;
    return css(to.map((v, i) => (i < 3 ? Math.round(v) : v)), l.alpha);
  };

  function drawStroke(ctx, layer, paths, closed, scale, state) {
    const l = look(layer, state.t, state.seed), colour = mixed(rgba(layer.color), l);
    const width = num(layer.width, 1) * scale * l.scale;
    if (!colour || !(width > 0)) return;
    let lines = paths;
    ctx.save();
    for (const effect of layer.effects || []) {
      if (effect && effect.type === "CIMGeometricEffectDashes" && Array.isArray(effect.dashTemplate)) {
        const dash = effect.dashTemplate.map(d => Math.max(0, num(d, 0)) * scale);
        if (dash.some(d => d > 0)) { ctx.setLineDash(dash); ctx.lineDashOffset = num(effect.offsetAlongLine, 0) * scale; }
      } else if (effect && effect.type === "CIMGeometricEffectOffset") lines = lines.map(p => beside(p, num(effect.offset, 0) * scale));
    }
    trace(ctx, lines, closed);
    ctx.strokeStyle = colour;
    ctx.lineWidth = width;
    ctx.lineCap = { Butt: "butt", Square: "square" }[layer.capStyle] || "round";
    ctx.lineJoin = { Miter: "miter", Bevel: "bevel" }[layer.joinStyle] || "round";
    ctx.miterLimit = Math.max(1, num(layer.miterLimit, 10));
    ctx.stroke();
    ctx.restore();
  }

  function drawFill(ctx, layer, paths, state) {
    const colour = mixed(rgba(layer.color), look(layer, state.t, state.seed));
    if (!colour) return;
    trace(ctx, paths, true);
    ctx.fillStyle = colour;
    ctx.fill("evenodd");
  }

  /** The part of a shape that is on the canvas: what is hatched or dotted is no more than what is seen. */
  function seen(ctx, paths) {
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
    for (const path of paths) for (const p of path) { x0 = Math.min(x0, p[0]); y0 = Math.min(y0, p[1]); x1 = Math.max(x1, p[0]); y1 = Math.max(y1, p[1]); }
    const w = ctx.canvas ? ctx.canvas.width : Infinity, h = ctx.canvas ? ctx.canvas.height : Infinity;
    return [x0, y0, x1, y1, Math.max(x0, -w * 0.5), Math.max(y0, -h * 0.5), Math.min(x1, w * 1.5), Math.min(y1, h * 1.5)];
  }

  function drawHatch(ctx, layer, paths, scale, state) {
    const [x0, y0, , , a, b, c, d] = seen(ctx, paths);
    const step = Math.max(LEAST_STEP, num(layer.separation, 5) * scale);
    if (!(c > a) || !(d > b)) return;
    ctx.save();
    trace(ctx, paths, true);
    ctx.clip("evenodd");
    const angle = -num(layer.rotation, 0) * Math.PI / 180, ux = Math.cos(angle), uy = Math.sin(angle);
    // Lines are numbered from the shape's own corner, so that they stay with it while the map is moved.
    const across = (x, y) => -(x - x0) * uy + (y - y0) * ux, way = (x, y) => (x - x0) * ux + (y - y0) * uy;
    const corners = [[a, b], [c, b], [a, d], [c, d]];
    const lo = Math.min(...corners.map(p => across(p[0], p[1]))), hi = Math.max(...corners.map(p => across(p[0], p[1])));
    const from = Math.min(...corners.map(p => way(p[0], p[1]))), to = Math.max(...corners.map(p => way(p[0], p[1])));
    const lines = [], more = Math.max(1, Math.ceil((hi - lo) / step / 2000));
    for (let i = Math.floor(lo / step); i * step <= hi; i += more) {
      const s = i * step + num(layer.offsetX, 0) * scale;
      lines.push([[x0 + from * ux - s * uy, y0 + from * uy + s * ux], [x0 + to * ux - s * uy, y0 + to * uy + s * ux]]);
    }
    for (const part of [...layersOf(layer.lineSymbol)].reverse()) if (part.enable !== false && part.type === "CIMSolidStroke") drawStroke(ctx, part, lines, false, scale, state);
    ctx.restore();
  }

  /** One mark, with its middle at x, y and its right turned by `angle` radians on the screen. */
  function drawMark(ctx, layer, x, y, angle, scale, state) {
    const l = look(layer, state.t, state.seed), size = num(layer.size, 10) * scale * l.scale;
    if (!(size > 0) || l.alpha <= 0) return;
    ctx.save();
    ctx.translate(x, y);
    ctx.rotate(angle);
    ctx.translate((num(layer.offsetX, 0) + l.x) * scale, -(num(layer.offsetY, 0) + l.y) * scale);
    ctx.rotate(((layer.rotateClockwise ? 1 : -1) * num(layer.rotation, 0) + l.turn) * Math.PI / 180);
    const anchor = layer.anchorPoint || {};

    if (layer.type === "CIMPictureMarker") {
      const image = picture(layer.url);
      if (image) {
        const w = size * (image.naturalWidth / image.naturalHeight) * num(layer.scaleX, 1);
        ctx.globalAlpha *= l.alpha;
        ctx.drawImage(image, -w / 2 - num(anchor.x, 0) * w, -size / 2 + num(anchor.y, 0) * size, w, size);
      }
      ctx.restore();
      return;
    }

    const f = layer.frame || { xmin: -5, ymin: -5, xmax: 5, ymax: 5 }, high = (f.ymax - f.ymin) || 1, wide = f.xmax - f.xmin;
    const unit = size / high, relative = layer.anchorPointUnits !== "Absolute";
    const cx = (f.xmin + f.xmax) / 2 + (relative ? num(anchor.x, 0) * wide : num(anchor.x, 0) * scale / unit);
    const cy = (f.ymin + f.ymax) / 2 + (relative ? num(anchor.y, 0) * high : num(anchor.y, 0) * scale / unit);
    const at = p => [(p[0] - cx) * unit, -(p[1] - cy) * unit];
    const inside = layer.scaleSymbolsProportionally === false ? scale : unit;

    for (const graphic of [...(layer.markerGraphics || [])].reverse()) {
      const g = (graphic && graphic.geometry) || {}, symbol = graphic && graphic.symbol;
      const own = { t: null, seed: 0 };
      const kept = parts => parts.map(p => (l.to || l.alpha < 1) && p.color ? { ...p, color: tinted(rgba(p.color), l) } : p);
      if (typeof graphic.textString === "string" && symbol) {
        const p = at([num(g.x, 0), num(g.y, 0)]), colour = colourOf(symbol.symbol) || [0, 0, 0, 1];
        ctx.fillStyle = mixed(colour, l);
        ctx.font = `${/bold/i.test(symbol.fontStyleName || "") ? "bold " : ""}${Math.max(1, num(symbol.height, 10) * inside)}px ${JSON.stringify(String(symbol.fontFamilyName || "sans-serif"))}, sans-serif`;
        ctx.textAlign = { Left: "left", Right: "right" }[symbol.horizontalAlignment] || "center";
        ctx.textBaseline = { Top: "top", Bottom: "bottom", Baseline: "alphabetic" }[symbol.verticalAlignment] || "middle";
        ctx.fillText(graphic.textString, p[0], p[1]);
        continue;
      }
      if (Number.isFinite(Number(g.x)) && !g.rings && !g.paths) {
        const p = at([Number(g.x), Number(g.y)]);
        // This server writes a plain mark as a point under a fill (CimEsri.cs): a disc that fills the frame.
        if (symbol && symbol.type === "CIMPolygonSymbol") drawShape(ctx, kept(layersOf(symbol)), [circle(size / 2).rings[0].map(q => [p[0] + q[0], p[1] + q[1]])], true, inside, own);
        else for (const part of [...layersOf(symbol)].reverse()) if (part.enable !== false && /Marker$/.test(part.type)) drawMark(ctx, part, p[0], p[1], 0, inside, own);
        continue;
      }
      const rings = g.rings || g.curveRings || (Number.isFinite(g.xmin) ? [[[g.xmin, g.ymin], [g.xmin, g.ymax], [g.xmax, g.ymax], [g.xmax, g.ymin], [g.xmin, g.ymin]]] : null);
      const paths = (rings || g.paths || g.curvePaths || []).map(r => flat(r).map(at));
      if (paths.length) drawShape(ctx, kept(layersOf(symbol)), paths, !!rings, inside, own);
    }
    ctx.restore();
  }

  function tinted(c, l) {
    const to = l.to && l.mix > 0 ? c.map((v, i) => v + (l.to[i] - v) * l.mix) : c;
    return [to[0], to[1], to[2], to[3] * l.alpha * 255];
  }

  function drawMarks(ctx, layer, paths, closed, scale, state) {
    const placement = layer.markerPlacement || {}, type = placement.type || "";
    if (closed && (/PolygonCenter/.test(type) || !type)) {
      const [x0, y0, x1, y1] = seen(ctx, paths);
      const p = state.middle || [(x0 + x1) / 2, (y0 + y1) / 2];
      drawMark(ctx, layer, p[0] + num(placement.offsetX, 0) * scale, p[1] - num(placement.offsetY, 0) * scale, 0, scale, state);
      return;
    }
    if (closed && /InsidePolygon/.test(type)) {
      const [x0, y0, , , a, b, c, d] = seen(ctx, paths);
      const sx = Math.max(LEAST_STEP * 2, num(placement.stepX, 16) * scale), sy = Math.max(LEAST_STEP * 2, num(placement.stepY, 16) * scale);
      if (!(c > a) || !(d > b)) return;
      const thin = Math.max(1, Math.ceil(Math.sqrt(((c - a) / sx) * ((d - b) / sy) / 20000)));
      ctx.save();
      trace(ctx, paths, true);
      ctx.clip("evenodd");
      for (let j = Math.floor((b - y0) / sy); y0 + j * sy <= d + sy; j += thin) {
        for (let i = Math.floor((a - x0) / sx); x0 + i * sx <= c + sx; i += thin) {
          drawMark(ctx, layer, x0 + (i + (placement.shiftOddRows && j % 2 ? 0.5 : 0)) * sx + num(placement.offsetX, 0) * scale,
            y0 + j * sy - num(placement.offsetY, 0) * scale, 0, scale, state);
        }
      }
      ctx.restore();
      return;
    }
    // On a line, or round the edge of a polygon.
    const w = ctx.canvas ? ctx.canvas.width : Infinity, h = ctx.canvas ? ctx.canvas.height : Infinity;
    const edge = (num(layer.size, 10) + Math.abs(num(layer.offsetX, 0)) + Math.abs(num(layer.offsetY, 0))) * scale * 2;
    for (const path of paths) {
      const line = measure(beside(path, num(placement.offset, 0) * scale));
      const by = travelled(layer, line, state.t, state.seed, scale);
      for (const d2 of moved(distances(placement, line, scale), by, line)) {
        const [x, y, way] = placeAt(line, d2);
        if (x < -edge || y < -edge || x > w + edge || y > h + edge) continue;
        drawMark(ctx, layer, x, y, placement.angleToLine === false ? 0 : way, scale, state);
      }
    }
  }

  /** Draws symbol layers on a shape given in pixels, the last of the list first. */
  function drawShape(ctx, layers, paths, closed, scale, state) {
    for (const layer of [...layers].reverse()) {
      if (layer.enable === false) continue;
      if (layer.type === "CIMSolidStroke") drawStroke(ctx, layer, paths, closed, scale, state);
      else if (layer.type === "CIMSolidFill" && closed) drawFill(ctx, layer, paths, state);
      else if (layer.type === "CIMHatchFill" && closed) drawHatch(ctx, layer, paths, scale, state);
      else if (/Marker$/.test(layer.type)) drawMarks(ctx, layer, paths, closed, scale, state);
    }
  }

  // --- on a map

  /** The maps that move, and the one being drawn: its moment, and whether anything on it moves. */
  const maps = new Map();
  let current = null;

  const seedOf = feature => {
    const id = String((feature && ((feature.getId && feature.getId()) ?? (feature.get && feature.get("objectid")))) ?? "");
    let h = 7;
    for (let i = 0; i < id.length; i += 1) h = (h * 31 + id.charCodeAt(i)) % 10007;
    return h / 10007;
  };

  /** The coordinates OpenLayers gives a renderer, as a list of paths or of points. */
  function pathsOf(coordinates, type) {
    if (type === "Point") return [[coordinates]];
    if (type === "MultiPoint") return coordinates.map(p => [p]);
    if (type === "LineString") return [coordinates];
    if (type === "MultiLineString" || type === "Polygon") return coordinates;
    if (type === "MultiPolygon") return coordinates.flat();
    return [];
  }

  /**
   * A symbol as OpenLayers styles, one for each symbol layer from the bottom up, or null when nothing in it is drawn here.
   * With `across`, the layers of all features are drawn before the next layer of any: crossing roads then join.
   */
  function styles(ol, ref, across = false) {
    const list = layersOf(ref);
    const drawable = list.filter(l => l.enable !== false && DRAWN.test(l.type || ""));
    if (!drawable.length) return list.length && list.every(l => l.enable === false) ? [] : null;
    return [...drawable].reverse().map((layer, order) => {
      const alive = animationsOf(layer).length > 0;
      const draw = (coordinates, state) => {
        const geometry = state.geometry, type = geometry.getType(), scale = PX * state.pixelRatio;
        const now = alive && current ? current.t : null;
        if (alive && current) current.moving = true;
        const say = { t: now, seed: alive ? seedOf(state.feature) : 0, middle: null };
        const paths = pathsOf(coordinates, type), ctx = state.context;
        if (/Point$/.test(type)) {
          if (/Marker$/.test(layer.type)) for (const [p] of paths) drawMark(ctx, layer, p[0], p[1], 0, scale, say);
        } else drawShape(ctx, [layer], paths, /Polygon$/.test(type), scale, say);
      };
      const style = new ol.style.Style({ renderer: draw });
      if (across) style.setZIndex(order);
      return style;
    });
  }

  /**
   * Makes a map move the symbols that move. Nothing is looked for: a symbol that moves says so when it is drawn, and the
   * next frame is asked for then. `onMoving(moving, playing)` is told when that changes, for the control that stops it.
   * It starts stopped for somebody who asked their system for less motion.
   */
  function animate(map, onMoving = () => {}) {
    if (maps.has(map)) return maps.get(map).control;
    const calm = !!(root.matchMedia && root.matchMedia("(prefers-reduced-motion: reduce)").matches);
    const held = { map, t: 0, moving: false, was: false, playing: !calm, last: 0, waiting: 0 };
    maps.set(map, held);
    map.on("precompose", () => {
      const now = performance.now();
      if (held.playing && held.last) held.t += Math.min(0.25, (now - held.last) / 1000);
      held.last = now;
      held.moving = false;
      current = held;
    });
    map.on("postrender", () => {
      if (current === held) current = null;
      if (held.moving !== held.was) { held.was = held.moving; onMoving(held.moving, held.playing); }
      if (held.moving && held.playing && !held.waiting) {
        held.waiting = setTimeout(() => { held.waiting = 0; map.render(); }, FRAME);
      }
      if (!held.moving) held.last = 0;
    });
    const control = {
      get playing() { return held.playing; },
      get moving() { return held.moving; },
      set(playing) { held.playing = !!playing; held.last = 0; onMoving(held.moving, held.playing); map.render(); },
      stop() { clearTimeout(held.waiting); maps.delete(map); },
    };
    held.control = control;
    // A map taken off its page is let go of.
    map.on("change:target", () => { if (!map.getTargetElement()) control.stop(); });
    return control;
  }

  /** The button that stops and starts the motion, as an OpenLayers control that is there only while something moves. */
  function playControl(ol, map, t = s => s) {
    const button = document.createElement("button");
    button.type = "button";
    const element = document.createElement("div");
    element.className = "cimplay ol-unselectable ol-control";
    element.hidden = true;
    element.append(button);
    let hold;
    const show = (moving, playing) => {
      // The place is kept while the pointer or the focus is on it: a layer panned out of view does not take it away.
      element.hidden = !moving && !element.contains(document.activeElement);
      const says = t(playing ? "Stop the motion of the map's symbols" : "Move the map's symbols");
      if (button.title !== says) { button.title = says; button.setAttribute("aria-label", says); }
      const shape = playing ? "M8 5v14M16 5v14" : "M8 5l11 7-11 7z";
      button.innerHTML = `<svg viewBox="0 0 24 24" width="18" height="18" fill="${playing ? "none" : "currentColor"}" stroke="currentColor" stroke-width="3" stroke-linejoin="round" aria-hidden="true" focusable="false"><path d="${shape}"/></svg>`;
    };
    hold = animate(map, show);
    show(hold.moving, hold.playing);
    button.addEventListener("click", () => hold.set(!hold.playing));
    map.addControl(new ol.control.Control({ element }));
    return hold;
  }

  /** A legend's swatch as a data picture, or null without a canvas. */
  function swatch(ref, w = 28, h = 18) {
    if (typeof document === "undefined") return null;
    const canvas = document.createElement("canvas"), k = 2;
    canvas.width = w * k;
    canvas.height = h * k;
    const ctx = canvas.getContext("2d");
    if (!ctx) return null;
    drawSwatch(ctx, ref, w, h, k);
    return canvas.toDataURL("image/png");
  }

  /** The symbol on a line, a mark or a square of `w` by `h`, from the canvas's own corner, at `k` pixels each. */
  function drawSwatch(ctx, ref, w, h, k = 1) {
    const kind = { CIMPointSymbol: "point", CIMLineSymbol: "line" }[inner(ref).type] || "polygon", state = { t: null, seed: 0, middle: null };
    const layers = layersOf(ref).filter(l => l.enable !== false);
    if (kind === "point") {
      const biggest = Math.max(1, ...layers.map(l => num(l.size, 0)));
      const scale = Math.min(PX * k, ((h - 2) * k) / biggest);
      for (const layer of [...layers].reverse()) if (/Marker$/.test(layer.type)) drawMark(ctx, layer, w * k / 2, h * k / 2, 0, scale, state);
    } else if (kind === "line") {
      const biggest = Math.max(1, ...layers.map(l => num(l.width ?? l.size, 0)));
      const scale = Math.min(PX * k, (h * k) / biggest);
      // One mark of a row stands for them all: the swatch is shorter than a step.
      const shown = layers.map(l => (l.markerPlacement ? { ...l, markerPlacement: { type: "CIMMarkerPlacementOnLine", relativeTo: "LineMiddle", angleToLine: l.markerPlacement.angleToLine } } : l));
      drawShape(ctx, shown, [[[k, h * k / 2], [(w - 1) * k, h * k / 2]]], false, scale, state);
    } else {
      const e = 3 * k;
      drawShape(ctx, layers, [[[e, e], [w * k - e, e], [w * k - e, h * k - e], [e, h * k - e], [e, e]]], true, PX * k * 0.75, state);
    }
  }

  const api = { isCim, draws: l => DRAWN.test((l || {}).type || ""), inner, layersOf, rgba, hex, fromHex, colourOf, colourOfLayer, paint, tint, resize, measure, placeAt, distances, moved, phase, look, travelled, moves,
    animationsOf, reorder, PRESETS, SHAPES, kindOf, newLayer, along, travel, swell, stroke, fill, marker, flat, beside, styles, animate, playControl, swatch, drawSwatch };
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaCim = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
