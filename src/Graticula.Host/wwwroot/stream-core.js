/*
  Studio's stream services, the part with no page in it — ADR-324.

  The schemas a new stream can start from (a template, or a hosted layer's own fields), the definition
  `POST /content/streams` takes, the sample `curl` the live-feed page shows, the subscribe address and the reading of
  one pushed observation. Nothing here touches the DOM or the network, so tests/studio-js runs all of it in Node.

  One global, GraticulaStream, because Studio's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  /** The field types a stream carries (ADR-324 §5.2); a layer's other fields are left out of a schema taken from it. */
  const FIELD_TYPES = ["esriFieldTypeString", "esriFieldTypeInteger", "esriFieldTypeSmallInteger", "esriFieldTypeDouble",
    "esriFieldTypeSingle", "esriFieldTypeDate", "esriFieldTypeGUID"];

  /** The geometry types a stream carries. */
  const GEOMETRY_TYPES = ["esriGeometryPoint", "esriGeometryMultipoint", "esriGeometryPolyline", "esriGeometryPolygon"];

  /** Names the server keeps for itself: every observation is given an objectid, and a layer's own are not observed. */
  const RESERVED = new Set(["objectid", "globalid", "shape", "shape_length", "shape_area"]);

  /** The templates a stream can start from. Field names are lower case, as a hosted layer's are. */
  const TEMPLATES = {
    vehicles: {
      label: "Vehicles",
      geometryType: "esriGeometryPoint",
      trackIdField: "track_id",
      startTimeField: "observed",
      fields: [
        { name: "track_id", type: "esriFieldTypeString", alias: "Vehicle", nullable: false },
        { name: "speed", type: "esriFieldTypeDouble", alias: "Speed", nullable: true },
        { name: "heading", type: "esriFieldTypeDouble", alias: "Heading", nullable: true },
        { name: "observed", type: "esriFieldTypeDate", alias: "Observed", nullable: true },
      ],
    },
    sensors: {
      label: "Sensors",
      geometryType: "esriGeometryPoint",
      trackIdField: "sensor_id",
      startTimeField: "observed",
      fields: [
        { name: "sensor_id", type: "esriFieldTypeString", alias: "Sensor", nullable: false },
        { name: "reading", type: "esriFieldTypeDouble", alias: "Reading", nullable: true },
        { name: "status", type: "esriFieldTypeString", alias: "Status", nullable: true },
        { name: "observed", type: "esriFieldTypeDate", alias: "Observed", nullable: true },
      ],
    },
  };

  /** A field a track can be named by: text or a whole number. */
  const canName = field => ["esriFieldTypeString", "esriFieldTypeInteger", "esriFieldTypeSmallInteger", "esriFieldTypeGUID"].includes(field.type);

  /**
   * A schema from a layer's document (`…/FeatureServer/{n}?f=json`): its geometry type and the fields a stream can
   * carry, with the ones left out named so the screen can say so.
   */
  function fromLayer(layer) {
    const kept = [];
    const left = [];
    for (const field of (layer && Array.isArray(layer.fields) ? layer.fields : [])) {
      const name = String(field.name || "");
      if (!name || RESERVED.has(name.toLowerCase()) || field.type === "esriFieldTypeOID" || field.type === "esriFieldTypeGlobalID"
        || field.type === "esriFieldTypeGeometry") continue;
      if (!FIELD_TYPES.includes(field.type)) { left.push(name); continue; }
      kept.push({ name, type: field.type, alias: field.alias || name, nullable: field.nullable !== false });
    }
    const geometryType = GEOMETRY_TYPES.includes(layer && layer.geometryType) ? layer.geometryType : null;
    const dates = kept.filter(f => f.type === "esriFieldTypeDate");
    return { geometryType, fields: kept, left, trackIdField: guessTrack(kept), startTimeField: dates.length ? dates[0].name : null };
  }

  /** The field most likely to name a track: one whose name says so, else the first text field, else the first that can. */
  function guessTrack(fields) {
    const able = fields.filter(canName);
    return (able.find(f => /(^|_)(track|vehicle|device|sensor|unit|asset)(_?id)?$|(^|_)id$/i.test(f.name))
      || able.find(f => f.type === "esriFieldTypeString") || able[0] || {}).name || null;
  }

  /** The fields a track may be named by, for the screen's choice. */
  const trackChoices = fields => fields.filter(canName).map(f => f.name);

  /**
   * The body `POST /content/streams` takes. `latest`, when given, is `{ service, layer }` — the hosted layer that keeps
   * each track's latest observation (ADR-324 §5.9).
   */
  function definition({ title, schema, trackIdField, wkid = schema.wkid || 4326, latest = null }) {
    const body = {
      title: String(title || "").trim(),
      geometryType: schema.geometryType,
      wkid,
      trackIdField,
      fields: schema.fields.map(f => ({ name: f.name, type: f.type, alias: f.alias || f.name, nullable: f.name === trackIdField ? false : f.nullable !== false })),
    };
    if (schema.startTimeField) body.startTimeField = schema.startTimeField;
    if (latest) body.latest = { service: latest.service, layer: latest.layer || 0 };
    return body;
  }

  /** What is wrong with a definition before it is sent, or [] — the server checks again (ADR-324 §5.2). */
  function problems(body) {
    const said = [];
    if (!body.title) said.push("Give the stream a title.");
    if (!body.geometryType) said.push("The layer's geometry is not one a stream carries.");
    if (!body.fields.length) said.push("The stream has no fields.");
    if (!body.trackIdField || !body.fields.some(f => f.name === body.trackIdField)) said.push("Choose the field that names each track.");
    return said;
  }

  /** A sample value of a field's type, for the sample observation. */
  function sampleValue(field, index) {
    switch (field.type) {
      case "esriFieldTypeString": return /status/i.test(field.name) ? "ok" : `${field.name.replace(/_?id$/i, "") || "track"}-${index + 1}`;
      case "esriFieldTypeInteger": case "esriFieldTypeSmallInteger": return 10 + index;
      case "esriFieldTypeDouble": case "esriFieldTypeSingle": return 12.5 + index;
      case "esriFieldTypeDate": return 1765180800000;
      case "esriFieldTypeGUID": return "{00000000-0000-4000-8000-00000000000" + (index + 1) + "}";
      default: return null;
    }
  }

  /** A geometry of the stream's type near a point, in the stream's own reference (4326 here). */
  function sampleGeometry(geometryType) {
    switch (geometryType) {
      case "esriGeometryMultipoint": return { points: [[29.0, 41.0], [29.01, 41.01]] };
      case "esriGeometryPolyline": return { paths: [[[29.0, 41.0], [29.01, 41.01]]] };
      case "esriGeometryPolygon": return { rings: [[[29.0, 41.0], [29.01, 41.0], [29.01, 41.01], [29.0, 41.0]]] };
      default: return { x: 29.0, y: 41.0 };
    }
  }

  /** One sample observation in Esri JSON, which `broadcast` takes as it is (ADR-324 §5.5). */
  function sampleObservation(service) {
    const attributes = {};
    for (const f of service.fields || []) {
      if (f.name !== (service.objectIdField || "objectid")) attributes[f.name] = sampleValue(f, 0);
    }
    return { geometry: sampleGeometry(service.geometryType), attributes };
  }

  /** Single quotes for a POSIX shell. */
  const shellQuote = text => `'${String(text).replace(/'/g, `'"'"'`)}'`;

  /**
   * The sample `curl` the page shows: a POST of one observation, with `$TOKEN` where a token goes — the page never
   * prints a token, since what is on a screen is copied into tickets and chat.
   */
  function curl(ingestUrl, service) {
    return [
      `curl -X POST ${shellQuote(ingestUrl)} \\`,
      `  -H "Authorization: Bearer $TOKEN" \\`,
      `  -H 'Content-Type: application/json' \\`,
      `  -d ${shellQuote(JSON.stringify(sampleObservation(service)))}`,
    ].join("\n");
  }

  /** The subscribe address for a service document, asking for Web Mercator, which the page's map draws in. */
  function socketUrl(service, token, outSR = 3857) {
    const stream = service && Array.isArray(service.streamUrls) ? service.streamUrls.find(s => s.transport === "ws") : null;
    const base = stream && Array.isArray(stream.urls) ? stream.urls[0] : null;
    if (!base) return null;
    const query = new URLSearchParams({ outSR: String(outSR) });
    if (token) query.set("token", token);
    return `${base}/subscribe?${query}`;
  }

  /**
   * One pushed message read: an observation (`{ track, x, y, attributes }` for a point, `geometry` for the rest), a
   * filter's answer (`{ filter }`), or null for anything else.
   */
  function readMessage(text, trackIdField) {
    let message;
    try { message = JSON.parse(text); } catch { return null; }
    if (!message || typeof message !== "object") return null;
    if ("filter" in message) return { filter: message.filter, error: message.error || null };
    const attributes = message.attributes;
    if (!attributes || typeof attributes !== "object") return null;
    const geometry = message.geometry || null;
    const track = attributes[trackIdField];
    return {
      track: track === undefined || track === null ? null : String(track),
      attributes,
      geometry,
      x: geometry && typeof geometry.x === "number" ? geometry.x : null,
      y: geometry && typeof geometry.y === "number" ? geometry.y : null,
    };
  }

  /**
   * Closes that are the server's answer rather than a dropped line, and are said and not retried: 4401 a private stream
   * with no token, 4404 not there or not shared, 4400 a refused parameter (ADR-324 §5.5). 1001 is not one: Esri's
   * code for a deleted stream is also what a restart or a proxy reload sends, so after 1001 or 1006 the page reads the
   * service's root and `afterGoingAway` decides.
   */
  const FINAL_CLOSES = { 4401: "private", 4404: "missing", 4400: "refused" };
  const isFinalClose = code => Object.prototype.hasOwnProperty.call(FINAL_CLOSES, code);

  /** Closes after which the page asks the service's root before trying again: going away, and a dropped line. */
  const askAfterClose = code => code === 1001 || code === 1006;

  /**
   * What the service's root says after a 1001 or a 1006: "retry", or a final "deleted", "missing" (not shared) or
   * "private". `status` is null when the request itself failed — the server is down or restarting — and that is retried,
   * as is a 5xx from a proxy in front of a restarting server. An Esri-style error body with code 404 is deleted even
   * when it came with 200.
   */
  function afterGoingAway(status, body) {
    if (status === null || status === undefined) return "retry";
    const code = body && body.error && typeof body.error.code === "number" ? body.error.code : null;
    if (status === 404 || code === 404) return "deleted";
    if (status === 401 || status === 499 || code === 401 || code === 499) return "private";
    if (status === 403 || code === 403) return "missing";
    // The message only: this server's 401 details mention "one that does not exist" while saying nothing of this one.
    if (body && body.error && /does not exist/i.test(String(body.error.message || ""))) return "deleted";
    return "retry";
  }

  /** The next wait before trying again, in seconds: doubled up to thirty. It goes back to two only once a connection proves itself. */
  const nextDelay = seconds => Math.min(Math.max(2, seconds) * 2, 30);

    /** How long a track goes unheard before the list calls it quiet. */
  const QUIET_AFTER_MS = 60000;

  /**
   * The list's rows from tracks in the order they were last heard (oldest first, as a Map keeps re-inserted keys): the
   * latest `limit`, newest first, each quiet when unheard for a minute, and how many more there are.
   */
  function trackRows(heard, now, limit = 12) {
    const all = [...heard].reverse();
    return {
      rows: all.slice(0, limit).map(([track, when]) => ({ track, when, quiet: now - when > QUIET_AFTER_MS })),
      more: Math.max(0, all.length - limit),
    };
  }

  /**
   * The rows the list shows. The chosen track is row 1. While the reader is in the list — focus or pointer inside it —
   * `frozen` is the order on screen and is kept: the times and quiet marks change, the rows do not move, so a row is
   * still the one under the pointer when it is clicked and the focused row is never pushed out (second design review,
   * 2026-12-08). Otherwise the newest are first. `more` counts the tracks not shown.
   */
  function listRows(heard, now, limit = 12, chosen = null, frozen = null) {
    const row = track => {
      const when = heard.get(track);
      return { track, when, quiet: now - when > QUIET_AFTER_MS };
    };
    let order;
    if (frozen) {
      order = frozen.filter(track => heard.has(track));
      if (chosen !== null && heard.has(chosen)) order = [chosen, ...order.filter(track => track !== chosen)]; // nothing dropped: one may have focus
    } else {
      order = [...heard.keys()].reverse();
      if (chosen !== null && heard.has(chosen)) order = [chosen, ...order.filter(track => track !== chosen)];
      order = order.slice(0, limit);
    }
    return { rows: order.map(row), more: Math.max(0, heard.size - order.length) };
  }

  /** "1 observation" / "12 observations". */
  const count = (n, one, many) => `${n.toLocaleString("en-US")} ${n === 1 ? one : many}`;

  /** A schema from what an address answered (`POST /content/streams/try-feed`): a field that names a track may not be empty. */
  function fromFeed(got) {
    return { geometryType: got.geometryType, wkid: got.wkid, left: [], trackIdField: got.trackIdField, startTimeField: got.startTimeField,
      fields: got.fields.map(f => ({ name: f.name, type: f.type, alias: f.from.slice(0, 64), nullable: true })) };
  }

  /** Which value goes in which field, for the fields whose names are not their values' own. */
  const feedMap = got => Object.fromEntries(got.fields.filter(f => f.name !== f.from).map(f => [f.name, f.from]));

  const api = {
    FIELD_TYPES, GEOMETRY_TYPES, TEMPLATES,
    fromLayer, fromFeed, feedMap, guessTrack, trackChoices, definition, problems,
    sampleValue, sampleObservation, curl, shellQuote, socketUrl, readMessage, count, trackRows, listRows, QUIET_AFTER_MS, FINAL_CLOSES, isFinalClose, askAfterClose, afterGoingAway, nextDelay,
  };

  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaStream = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
