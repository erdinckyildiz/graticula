/*
  ArcGIS symbols and class renderers as OpenLayers styles, for every Studio page that draws a feature layer — D-502,
  2026-12-10. The map viewer (webmap.js, `wmSymbolStyle` and the class half of `wmRendererStyle`) and the dashboard's
  map (dashboard.js) each had their own copy, and the dashboard's had drifted: it drew a picture marker as a circle, a
  polygon whose outline is null with one, and a feature without a value in none of a unique-value renderer's classes
  where the viewer drew it in ArcGIS's "<Null>" class (2026-10-10), and a line or polygon layer without a renderer as
  nothing, its one-colour style being a marker only. Both now call this file.

  From the web map specification's symbol and renderer objects (developers.arcgis.com/web-map-specification/objects/
  esriSMS_symbol/, esriSLS_symbol/, esriSFS_symbol/, esriPMS_symbol/, uniqueValue_renderer/, classBreaks_renderer/):
  sizes and widths are points (1.333 px each); a missing value is matched as the server matches it — the "<Null>" class
  first, then ""; a value under a class-break renderer's `minValue` takes its default symbol.

  One global, GraticulaEsriSymbols, because Studio's classic scripts share one namespace. `ol` is passed in, so the
  logic that does not draw is testable without OpenLayers.
*/
(function (root) {
  "use strict";

  /** An Esri colour array as CSS rgba(), or `fallback`. */
  function colour(rgba, fallback) {
    if (!Array.isArray(rgba) || rgba.length < 3) return fallback;
    const alpha = rgba.length > 3 ? rgba[3] / 255 : 1;
    return `rgba(${rgba[0]}, ${rgba[1]}, ${rgba[2]}, ${alpha})`;
  }

  /** Points to pixels, as ArcGIS symbol sizes are points. */
  const px = pt => (Number(pt) || 0) * 1.333;

  /**
   * A layer drawn in one colour — a hex `#rrggbb` — whatever its geometry: a marker for points, a line, and a
   * translucent fill under it for polygons. For a layer with no renderer, or one whose symbol draws nothing.
   */
  function plainStyle(ol, hex) {
    return new ol.style.Style({
      fill: new ol.style.Fill({ color: hex + "44" }),
      stroke: new ol.style.Stroke({ color: hex, width: 2 }),
      image: new ol.style.Circle({
        radius: 5,
        fill: new ol.style.Fill({ color: hex }),
        stroke: new ol.style.Stroke({ color: "#fff", width: 1.3 }),
      }),
    });
  }

  /**
   * A marker's `xoffset` and `yoffset`, in points, as OpenLayers' displacement in pixels: both count right and up, so
   * a pin whose picture is drawn above its point — `yoffset` 8 or 12 in most Coordinate Conversion symbols — stands on
   * it rather than over it. Read from 2026-12-24; before then every marker was drawn centred on its point.
   */
  const shift = symbol => [px(Number(symbol.xoffset) || 0), px(Number(symbol.yoffset) || 0)];

  /** A marker's `angle`, degrees counter-clockwise in ArcGIS, as OpenLayers' rotation, radians clockwise. */
  const turn = symbol => -(Number(symbol.angle) || 0) * Math.PI / 180;

  /**
   * A renderer with each class's whole symbol in the place of the simple one beside it: this server publishes
   * `cimSymbol` where a simple symbol cannot carry what the layer is drawn with (ADR-373). As it is where nothing does.
   */
  function whole(renderer) {
    const cim = root.GraticulaCim;
    if (!renderer || !cim) return renderer;
    const own = entry => (entry && cim.isCim(entry.cimSymbol) ? { ...entry, symbol: entry.cimSymbol } : entry);
    const out = own(renderer);
    const richer = list => Array.isArray(list) && list.some(e => e && e.cimSymbol);
    if (!cim.isCim(renderer.defaultCimSymbol) && !richer(renderer.uniqueValueInfos) && !richer(renderer.classBreakInfos)) return out;
    return { ...out,
      ...(cim.isCim(renderer.defaultCimSymbol) ? { defaultSymbol: renderer.defaultCimSymbol } : {}),
      ...(renderer.uniqueValueInfos ? { uniqueValueInfos: renderer.uniqueValueInfos.map(own) } : {}),
      ...(renderer.classBreakInfos ? { classBreakInfos: renderer.classBreakInfos.map(own) } : {}) };
  }

  /** One ArcGIS symbol as an OpenLayers style, or null when it names nothing drawable. */
  function symbolStyle(ol, symbol, fallback, across = false) {
    if (!symbol) return null;
    // A multilayer symbol is as many styles as it has layers (cim-symbols.js, ADR-373).
    if (root.GraticulaCim && root.GraticulaCim.isCim(symbol)) return root.GraticulaCim.styles(ol, symbol, across);
    switch (symbol.type) {
      case "esriSFS": {
        const outline = symbol.outline || {};
        return new ol.style.Style({
          fill: new ol.style.Fill({ color: colour(symbol.color, "rgba(0,0,0,0)") }),
          stroke: outline.color === null || symbol.outline === null
            ? undefined
            : new ol.style.Stroke({ color: colour(outline.color, fallback), width: Math.max(px(outline.width ?? 0.75), 0.5) }),
        });
      }
      case "esriSLS":
        return new ol.style.Style({
          stroke: new ol.style.Stroke({ color: colour(symbol.color, fallback), width: Math.max(px(symbol.width ?? 1), 0.5) }),
        });
      case "esriSMS": {
        const outline = symbol.outline || {};
        return new ol.style.Style({
          image: new ol.style.Circle({
            radius: Math.max(px(symbol.size ?? 6) / 2, 2),
            fill: new ol.style.Fill({ color: colour(symbol.color, fallback) }),
            stroke: new ol.style.Stroke({ color: colour(outline.color, "#fff"), width: Math.max(px(outline.width ?? 0.75), 0.5) }),
            displacement: shift(symbol),
          }),
        });
      }
      case "esriPMS":
        return symbol.imageData
          ? new ol.style.Style({
            image: new ol.style.Icon({
              src: `data:${symbol.contentType || "image/png"};base64,${symbol.imageData}`,
              width: px(symbol.width || 16),
              height: px(symbol.height || 16),
              displacement: shift(symbol),
              rotation: turn(symbol),
            }),
          })
          : null;
      default:
        return null;
    }
  }

  /**
   * A unique-value or class-break renderer as `{ style: feature => Style | null, fields }`, or null for any other
   * renderer. A value in no class takes the default symbol, or is not drawn without one; a class whose symbol cannot be
   * drawn is as if it were not there; of two classes with one value the last is kept.
   */
  function classStyle(ol, given, fallback) {
    const renderer = whole(given);
    if (!renderer) return null;
    const across = !!(renderer.symbolLayerDrawing && renderer.symbolLayerDrawing.useSymbolLayerDrawing);
    const other = symbolStyle(ol, renderer.defaultSymbol, fallback, across);
    if (renderer.type === "uniqueValue" && renderer.field1) {
      const byValue = new Map();
      for (const entry of renderer.uniqueValueInfos || []) {
        const style = symbolStyle(ol, entry.symbol, fallback, across);
        if (style) byValue.set(String(entry.value), style);
      }
      // A missing value is matched as the server matches it: ArcGIS's "<Null>" class first, then "".
      const missing = byValue.get("<Null>") || byValue.get("");
      return {
        style: feature => {
          const value = feature.get(renderer.field1);
          return (value === null || value === undefined ? missing : byValue.get(String(value))) || other || null;
        },
        fields: [renderer.field1],
      };
    }
    if (renderer.type === "classBreaks" && renderer.field) {
      const breaks = (renderer.classBreakInfos || []).map(entry => ({ max: Number(entry.classMaxValue), style: symbolStyle(ol, entry.symbol, fallback, across) }))
        .sort((a, b) => a.max - b.max);
      const minimum = Number(renderer.minValue ?? -Infinity);
      return {
        style: feature => {
          const value = Number(feature.get(renderer.field));
          if (!Number.isFinite(value) || value < minimum) return other || null;
          const hit = breaks.find(b => value <= b.max);
          return (hit && hit.style) || other || null;
        },
        fields: [renderer.field],
      };
    }
    return null;
  }

  /**
   * The CSS of a swatch for a layer drawn in its one colour (plainStyle): the fill at the alpha the map draws it with,
   * inside the outline the map draws round it — not a solid square the map never shows (UX re-check of 2026-12-10).
   */
  function plainSwatchCss(hex) {
    const c = /^#[0-9a-f]{6}$/i.test(String(hex || "")) ? hex : "#888888";
    return `background:${c}44;border:2px solid ${c};box-sizing:border-box`;
  }

  /**
   * A legend's swatch for one symbol, as HTML: a picture marker's own picture, a marker's circle, a line's stroke and a
   * fill's square with its outline. Every value in it is a number or a checked base64 picture, so it is safe to insert.
   * Without a symbol, a square of `fallback` (a CSS colour the caller already trusts).
   */
  function swatchHtml(symbol, fallback) {
    const box = (style, extra = "") => `<span class="esw${extra}" aria-hidden="true" style="${style}"></span>`;
    const safe = c => (/^(transparent|#[0-9a-f]{3,8}|rgba?\([\d.,\s%]+\)|var\(--[\w-]+\))$/i.test(String(c || "")) ? c : "#888");
    if (!symbol) return /^#[0-9a-f]{6}$/i.test(String(fallback || "")) ? box(plainSwatchCss(fallback)) : box(`background:${safe(fallback)}`);
    if (symbol.type === "esriPMS" && /^[A-Za-z0-9+/=]+$/.test(String(symbol.imageData || ""))
      && /^image\/(png|jpeg|gif|webp)$/.test(String(symbol.contentType || "image/png"))) {
      return `<img class="esw esw-pic" alt="" src="data:${symbol.contentType || "image/png"};base64,${symbol.imageData}">`;
    }
    if (root.GraticulaCim && root.GraticulaCim.isCim(symbol)) {
      const drawn = root.GraticulaCim.swatch(symbol);
      return drawn ? `<img class="esw esw-pic" alt="" src="${drawn}">` : swatchHtml(null, fallback);
    }
    const fill = colour(symbol.color, fallback);
    const outline = symbol.outline || {};
    const edge = outline && outline.color !== null && symbol.outline !== null ? colour(outline.color, "transparent") : "transparent";
    if (symbol.type === "esriSMS") return box(`background:${safe(fill)};border:1px solid ${safe(edge)};border-radius:50%`);
    if (symbol.type === "esriSLS") return box(`background:none;border-top:${Math.max(1, Math.round(px(symbol.width ?? 1)))}px solid ${safe(fill)};height:0;align-self:center`, " esw-line");
    if (symbol.type === "esriSFS") return box(`background:${safe(colour(symbol.color, "rgba(0,0,0,0)"))};border:1px solid ${safe(edge)}`);
    return swatchHtml(null, fallback);
  }

  const api = { colour, px, plainStyle, plainSwatchCss, symbolStyle, classStyle, swatchHtml, whole };
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaEsriSymbols = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
