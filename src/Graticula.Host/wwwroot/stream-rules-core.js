/*
  What a stream does with what it receives, the part with no page in it — ADR-381.

  The rules as sentences for the live-feed page, how a feed's last read went, what is missing from a form before it is sent,
  and the hosted layer a history or an alert is written to. Nothing here touches the DOM or the network, so tests/studio-js
  runs all of it in Node.

  One global, GraticulaStreamRules, because Studio's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  const MINUTE = 60, HOUR = 3600;

  /** Seconds as the largest unit that says them whole: 90 is 90 seconds, 120 is 2 minutes. */
  function span(seconds) {
    if (seconds % HOUR === 0 && seconds >= HOUR) return { n: seconds / HOUR, unit: "hours" };
    if (seconds % MINUTE === 0 && seconds >= MINUTE) return { n: seconds / MINUTE, unit: "minutes" };
    return { n: seconds, unit: "seconds" };
  }

  const seconds = (n, unit) => Math.round(Number(n) * (unit === "hours" ? HOUR : unit === "minutes" ? MINUTE : 1));

  /** The server an address is on, or the address when it is not one yet. */
  function host(url) {
    try { return new URL(String(url).replace("{secret}", "x")).host; } catch { return String(url); }
  }

  const isSocket = url => /^wss?:/i.test(String(url || "").trim());

  /** One sentence for how often, whole for each case: a language orders the number and the unit its own way. */
  function often(everySeconds, from) {
    const { n, unit } = span(everySeconds);
    if (unit === "hours") return n === 1 ? `Reads ${from} every hour.` : `Reads ${from} every ${n} hours.`;
    if (unit === "minutes") return n === 1 ? `Reads ${from} every minute.` : `Reads ${from} every ${n} minutes.`;
    return `Reads ${from} every ${n} seconds.`;
  }

  /** The rules, a sentence each, in the order they are applied. */
  function summary(rules) {
    const said = [];
    const feed = rules.feed, motion = rules.motion;
    if (feed) said.push(isSocket(feed.url) ? `Listens to ${host(feed.url)}.` : often(feed.everySeconds, host(feed.url)));
    if (motion) said.push("Computes how each track moves.");
    const tags = (rules.tags || []).length, computed = (rules.calculate || []).length, alerts = (rules.alerts || []).length;
    if (tags) said.push(tags === 1 ? "Looks up 1 place." : `Looks up ${tags} places.`);
    if (computed) said.push(computed === 1 ? "Computes 1 field." : `Computes ${computed} fields.`);
    if (rules.keep) said.push(`Keeps only observations where ${rules.keep}.`);
    if (alerts) said.push(alerts === 1 ? "Raises 1 alert." : `Raises ${alerts} alerts.`);
    if (rules.history) {
      const layer = shown(rules.history.layer.service);
      said.push(rules.history.days ? (rules.history.days === 1 ? `Keeps one day of history in ${layer}.` : `Keeps ${rules.history.days} days of history in ${layer}.`)
        : `Keeps every observation in ${layer}.`);
    }
    return said;
  }

  const shown = service => String(service || "").replace(/^hosted\//, "");

  /** How the feed is going: `{ text, bad }`, or null when it has not been read. `time` writes a time. */
  function feedSays(feed, status, time) {
    if (!feed) return null;
    if (!status || !status.at) return { text: isSocket(feed.url) ? "Opening the connection…" : "Not read yet.", bad: false };
    const at = time(status.at);
    if (status.error) return { text: `The last read, at ${at}, failed.`, why: String(status.error), bad: true };
    const n = status.read || 0, sent = status.sent || 0, skipped = status.skipped || 0;
    if (!n && status.reason) return { text: `What came at ${at} could not be read.`, why: String(status.reason), bad: true };
    if (!n) return { text: `Read at ${at}. The answer had no entries.`, bad: false };
    if (!skipped) return { text: `Read at ${at}. Entries: ${n}. Sent on: ${sent}.`, bad: false };
    return { text: `Read at ${at}. Entries: ${n}. Sent on: ${sent}. Left out: ${skipped}.`, why: String(status.reason || ""), bad: sent === 0 && skipped === n };
  }

  /** The kinds of alert, as the form offers them. */
  const KINDS = [
    ["match", "An observation meets a condition"],
    ["enter", "A track enters an area"],
    ["leave", "A track leaves an area"],
    ["inside", "A track has been inside an area"],
    ["outside", "A track has been outside every area"],
    ["idle", "A track stands still"],
    ["silent", "A track is not heard from"],
  ];

  const AREAL = new Set(["enter", "leave", "inside", "outside"]);

  /** What an alert's form shows for its kind. */
  const asks = when => ({
    area: AREAL.has(when),
    areaName: when === "enter" || when === "leave" || when === "inside",
    minutes: when !== "enter" && when !== "leave",
    needsMinutes: when === "idle" || when === "silent",
    metres: when === "idle",
    where: when !== "silent",
    needsWhere: when === "match",
  });

  /** An alert in one sentence, whole for each kind; without an area's name when the area has none. */
  function alertSays(alert) {
    const { when, track, area } = alert;
    if (when === "enter") return `${track} entered ${area}.`;
    if (when === "leave") return `${track} left ${area}.`;
    if (when === "inside") return `${track} is staying in ${area}.`;
    if (when === "outside") return `${track} is staying outside.`;
    if (when === "idle") return `${track} is standing still.`;
    if (when === "silent") return `${track} is not heard from.`;
    return `${track} meets the condition.`;
  }

  /**
   * What is missing, before the server is asked: `{ part, row, field, text }` for each, in the form's order. What only the
   * server knows — whether an expression reads, whether a layer may be written to — it says itself.
   */
  function missing(rules) {
    const said = [];
    const say = (part, row, field, text) => said.push({ part, row, field, text });
    const feed = rules.feed;
    if (feed) {
      if (!/^(https?|wss?):\/\/./i.test(feed.url)) say("feed", null, "url", "Enter an address that starts with https:// or wss://.");
      if (!isSocket(feed.url) && !(feed.everySeconds >= 10 && feed.everySeconds <= 86400)) say("feed", null, "every", "An address is read every 10 seconds to every 24 hours.");
      if (!!feed.xField !== !!feed.yField) say("feed", null, feed.xField ? "yField" : "xField", "Name both the x and the y value, or neither.");
    }
    (rules.tags || []).forEach((tag, i) => {
      if (!tag.layer) say("tags", i, "service", "Choose a polygon layer.");
      else if (!tag.from) say("tags", i, "from", "Choose the field to take.");
      if (!tag.field) say("tags", i, "field", "Name the field to write to.");
    });
    (rules.calculate || []).forEach((c, i) => {
      if (!c.field) say("calculate", i, "field", "Name the field to write to.");
      if (!c.expression) say("calculate", i, "expression", "Write an expression.");
    });
    const names = new Set();
    (rules.alerts || []).forEach((alert, i) => {
      const wants = asks(alert.when), name = (alert.name || "").toLowerCase();
      if (!name) say("alerts", i, "name", "Name the alert.");
      else if (names.has(name)) say("alerts", i, "name", "Another alert has this name.");
      names.add(name);
      if (wants.area && !alert.area) say("alerts", i, "service", "Choose a polygon layer.");
      if (wants.needsWhere && !alert.where) say("alerts", i, "where", "Write a condition.");
      if (wants.metres && !(alert.metres > 0)) say("alerts", i, "metres", "Say how many metres count as standing still.");
      if (wants.needsMinutes && !(alert.minutes > 0)) say("alerts", i, "minutes", "Say how many minutes.");
      if (alert.webhook && !/^https?:\/\/./i.test(alert.webhook)) say("alerts", i, "webhook", "Enter an address that starts with https://.");
    });
    if (rules.history && !rules.history.layer) say("history", null, "service", "Choose a layer, or make one.");
    if (rules.history && rules.history.days !== undefined && !(Number.isInteger(rules.history.days) && rules.history.days >= 1 && rules.history.days <= 36500)) {
      say("history", null, "days", "History is kept for 1 to 36,500 days.");
    }
    return said;
  }

  /** An alert's own values in the layer it is written to (StreamAlerts.Columns). */
  const ALERT_FIELDS = [
    { name: "alert", type: "esriFieldTypeString", alias: "Alert", length: 100 },
    { name: "alert_kind", type: "esriFieldTypeString", alias: "Raised for", length: 20 },
    { name: "track", type: "esriFieldTypeString", alias: "Track", length: 256 },
    { name: "area", type: "esriFieldTypeString", alias: "Area", length: 256 },
    { name: "raised_at", type: "esriFieldTypeDate", alias: "Raised" },
  ];

  /** `createParameters` of a hosted layer that holds a stream's observations, and an alert's own values when it is for alerts. */
  function newLayer(name, definition, forAlerts) {
    const held = new Set();
    const fields = [];
    for (const f of [...(forAlerts ? ALERT_FIELDS : []), ...definition.fields]) {
      const key = f.name.toLowerCase();
      // A stream's own field of an alert's name gives way: the alert's is what the layer is for.
      if (held.has(key) || key === "globalid" || key === "objectid") continue;
      held.add(key);
      fields.push({ name: f.name, type: f.type, alias: f.alias || f.name, nullable: true, ...(f.type === "esriFieldTypeString" ? { length: f.length || 256 } : {}) });
    }
    return { name, spatialReference: { wkid: definition.wkid }, layers: [{ name, type: "Feature Layer", geometryType: definition.geometryType, fields }] };
  }

  /** A service name from a title, not one of those taken. */
  function layerName(title, suffix, taken) {
    const latin = String(title).normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/ı/g, "i").replace(/[^A-Za-z0-9]+/g, "_").replace(/^_+|_+$/g, "").slice(0, 40);
    const base = `${/^[A-Za-z]/.test(latin) ? latin : "stream" + (latin ? "_" + latin : "")}_${suffix}`;
    const held = new Set(taken.map(t => shown(t).toLowerCase()));
    let name = base;
    for (let n = 2; held.has(name.toLowerCase()); n++) name = `${base}_${n}`;
    return name;
  }

  /** The alerts whose deliveries fail now, one line each: their newest tried delivery failed. `{ name, given, why }`. */
  function failing(alerts) {
    const seen = new Map();
    for (const a of alerts) {
      const tried = a.delivery === "sent" || a.delivery === "failed" || (a.delivery === "waiting" && a.attempts > 0);
      if (tried && !seen.has(a.name)) seen.set(a.name, a.delivery === "sent" ? null : { name: a.name, given: a.delivery === "failed", why: String(a.error || "") });
    }
    return [...seen.values()].filter(Boolean);
  }

  /** A layer that is made when the rules are saved: its service name with a mark no service name has. */
  const PENDING = "+";
  const pending = service => String(service || "").startsWith(PENDING);

  const api = { failing, PENDING, pending, span, seconds, host, isSocket, summary, shown, feedSays, KINDS, asks, alertSays, missing, ALERT_FIELDS, newLayer, layerName };

  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaStreamRules = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
