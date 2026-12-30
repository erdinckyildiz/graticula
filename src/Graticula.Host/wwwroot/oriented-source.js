/*
  Reading a layer of oriented imagery — ADR-374: its cameras, a camera's picture, the ground's height round it and its
  depth image. Map Viewer (webmap-oriented.js) and Scene Viewer (scene-oriented.js, ADR-375) read a layer through this one
  file, so a picture is found and fetched alike in both. The page gives how a request is made; a layer here is
  `{ url, info, properties }`: its address, its service document and its oriented imagery properties.
*/
(function (root) {
  "use strict";

  const O = root.GraticulaOriented;
  /** The most cameras read at once; a larger layer is read round the place that was asked about. */
  const MOST = 5000;

  /** The path a camera's feature gives its picture, as the layer's prefix and suffix complete it. */
  function pathOf(properties, cam, what) {
    const p = properties || {}, value = (what === "video" && O.field(cam.attributes, "videoPath")) || O.field(cam.attributes, "imagePath");
    if (!value) return null;
    return /:\/\//.test(value) ? value : `${p[`${what}PathPrefix`] || ""}${value}${p[`${what}PathSuffix`] || ""}`;
  }

  /**
   * @param {object} page
   * @param {(key: string, ...values) => string} page.t The page's translation.
   * @param {(url: string, init?: object) => Promise<object>} page.json A request that answers JSON, with the reader's token.
   * @param {() => string|null} page.token The reader's token, sent to this server only.
   */
  function reader({ t, json, token }) {
    const own = url => { try { return new URL(url, location.href).origin === location.origin; } catch { return false; } };
    const signed = url => (own(url) && token() ? { headers: { Authorization: `Bearer ${token()}` } } : own(url) ? {} : { credentials: "omit" });
    const params = more => String(new URLSearchParams(Object.entries(more).filter(([, v]) => v !== undefined && v !== null)));

    async function blob(url, progress = null) {
      let answer;
      try { answer = await fetch(url, signed(url)); } catch {
        throw new Error(own(url) ? t("The server could not be reached. Try again.") : t("The picture is on another server, which this page may not read."));
      }
      if (!answer.ok) {
        const said = await answer.json().catch(() => null), failure = new Error((said && said.error && said.error.message) || t("The picture could not be read ({0}).", answer.status));
        failure.status = answer.status;
        throw failure;
      }
      const total = Number(answer.headers.get("Content-Length")), type = answer.headers.get("Content-Type") || "";
      if (!progress || !total || !answer.body) return answer.blob();
      const stream = answer.body.getReader(), parts = [];
      for (let got = 0; ;) {
        const { done, value } = await stream.read();
        if (done) break;
        parts.push(value);
        got += value.length;
        progress(Math.min(1, got / total));
      }
      return new Blob(parts, { type });
    }

    /**
     * The layer's cameras: every one of a layer that is not large, else those round a place in Web Mercator. `extra` is
     * put in every query (a time window). Answers `{ cameras, whole, count }`.
     */
    async function cameras(layer, { where = "1=1", extra = {}, place = null } = {}) {
      const { info, properties } = layer, page = Math.min(2000, info.maxRecordCount || 1000), found = [];
      const ask = more => json(`${layer.url}/query?${params({ where, ...extra, f: "json", ...more })}`);
      const count = (await ask({ returnCountOnly: true })).count || 0, whole = count <= MOST;
      const reach = Math.max(500, Number(properties.maximumDistance) || 0, (Number(properties.farDistance) || 0) * 2) * Math.cosh((place || [0, 0])[1] / 6378137);
      const near = whole ? {} : !place ? null : { geometry: [place[0] - reach, place[1] - reach, place[0] + reach, place[1] + reach].join(","), geometryType: "esriGeometryEnvelope", inSR: 3857, spatialRel: "esriSpatialRelIntersects" };
      if (near) for (let at = 0; at < MOST; at += page) {
        const answer = await ask({ ...near, outFields: "*", returnGeometry: true, returnZ: true, outSR: 3857, resultOffset: at, resultRecordCount: page, orderByFields: info.objectIdField || undefined });
        for (const f of answer.features || []) if (f.geometry && Number.isFinite(f.geometry.x)) {
          const cam = O.camera(f.attributes, properties, f.geometry);
          cam.id = f.attributes[info.objectIdField || "objectid"] ?? cam.id;
          cam.feature = f;
          found.push(cam);
        }
        if (!answer.exceededTransferLimit && (answer.features || []).length < page) break;
      }
      return { cameras: found, whole, count };
    }

    async function picture(layer, cam, what, progress = null, small = false) {
      const { info } = layer, path = pathOf(layer.properties, cam, what);
      if (path) {
        // This server brings its layers' pictures itself; another server's are where their path says.
        if ((info.orientedImageryInfo || {}).imagesFromService) return blob(`${layer.url}/${cam.id}/${what}${small ? "?thumbnail=240" : ""}`, progress);
        return blob(path, progress);
      }
      if (!info.hasAttachments) throw new Error(t("This feature names no picture."));
      const said = await json(`${layer.url}/${cam.id}/attachments?f=json`), one = (said.attachmentInfos || []).find(a => String(a.contentType).startsWith(what === "video" ? "video/" : "image/"));
      if (!one) throw new Error(t("This feature names no picture and has none attached."));
      const whole = await blob(`${layer.url}/${cam.id}/attachments/${one.id}`, progress);
      if (!small) return whole;
      const bitmap = await createImageBitmap(whole, { resizeWidth: 240, resizeQuality: "medium" }), canvas = document.createElement("canvas");
      canvas.width = bitmap.width; canvas.height = bitmap.height;
      canvas.getContext("2d").drawImage(bitmap, 0, 0);
      bitmap.close();
      return new Promise(yes => canvas.toBlob(yes, "image/jpeg", 0.8));
    }

    /** The ground's height round a camera, over the ground under it, from the layer's elevation service; null without one. */
    async function heights(layer, cam) {
      const source = (layer.properties || {}).elevationSource || {};
      if (!source.url) return null;
      const n = 17, reach = Math.min(2000, Math.max(cam.far * 1.5, cam.height * 3)) / cam.k, step = 2 * reach / (n - 1), points = [];
      for (let j = 0; j < n; j++) for (let i = 0; i < n; i++) points.push([cam.x - reach + i * step, cam.y - reach + j * step]);
      const url = new URL(source.url, location.href).href.replace(/\/$/, "");
      const said = await json(`${url}/getSamples`, { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: params({ f: "json", geometryType: "esriGeometryMultipoint",
        geometry: JSON.stringify({ points, spatialReference: { wkid: 102100, latestWkid: 3857 } }), returnFirstValueOnly: true, ...(source.rasterFunction && source.rasterFunction !== "None" ? { renderingRule: JSON.stringify({ rasterFunction: source.rasterFunction }) } : {}) }) });
      const grid = new Array(n * n).fill(NaN);
      (said.samples || []).forEach((s, i) => { grid[s.locationId ?? i] = Number.parseFloat(s.value); });
      const at = (x, y) => {
        const u = Math.min(n - 1.001, Math.max(0, (x / cam.k + reach) / step)), v = Math.min(n - 1.001, Math.max(0, (y / cam.k + reach) / step)), i = Math.floor(u), j = Math.floor(v), a = u - i, b = v - j;
        return (grid[j * n + i] * (1 - a) + grid[j * n + i + 1] * a) * (1 - b) + (grid[(j + 1) * n + i] * (1 - a) + grid[(j + 1) * n + i + 1] * a) * b;
      };
      const ground = at(0, 0), over = Number.isFinite(ground) ? (x, y) => { const h = at(x, y) - ground; return Number.isFinite(h) ? h : 0; } : null;
      if (over) over.ground = ground;
      return over;
    }

    async function depth(layer, cam) {
      const path = O.field(cam.attributes, "depthImage") || O.field(cam.attributes, "depthImagePath");
      if (!path || !(layer.info.orientedImageryInfo || {}).imagesFromService) return null;
      const url = `${layer.url}/${cam.id}/depth`, answer = await fetch(url, signed(url));
      if (!answer.ok) return null;
      return { w: Number(answer.headers.get("X-Depth-Width")), h: Number(answer.headers.get("X-Depth-Height")), data: new Float32Array(await answer.arrayBuffer()) };
    }

    return { cameras, picture, heights, depth };
  }

  root.GraticulaOrientedSource = { reader, pathOf, MOST };
})(window);
