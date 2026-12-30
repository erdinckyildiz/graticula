/*
  What Studio's knowledge graph page knows without a page — ADR-388 §5.6: where the entities of a chart stand, what a graph's types
  lack, rows of a table as entities and relationships, and tables as text. No document and no server, so that Node tests it.
*/
(function (root) {
  "use strict";

  const PROPERTY_TYPES = ["text", "long", "integer", "number", "date", "datetime", "yesno", "choice", "link", "place"];
  const list = v => (Array.isArray(v) ? v : []);
  const copy = v => JSON.parse(JSON.stringify(v));

  // ------------------------------------------------------------------------------------------------- the types

  /** The graph as the page works on it: every list there, every label filled. */
  function read(graph) {
    const g = graph && typeof graph === "object" ? copy(graph) : {};
    const properties = t => list(t.properties).map(p => ({ ...p, label: p.label || p.name, type: p.type || "text", required: !!p.required, options: list(p.options) }));
    return { ...g, entityTypes: list(g.entityTypes).map(t => ({ ...t, label: t.label || t.name, properties: properties(t) })),
      relationshipTypes: list(g.relationshipTypes).map(t => ({ ...t, label: t.label || t.name, from: list(t.from), to: list(t.to), properties: properties(t) })), charts: list(g.charts) };
  }
  /** What is saved: nothing that says nothing. */
  function written(graph) {
    const g = copy(graph);
    for (const t of [...g.entityTypes, ...g.relationshipTypes]) {
      for (const p of t.properties) { if (!p.required) delete p.required; if (p.type !== "choice") delete p.options; }
      for (const k of ["title", "key"]) if (!t[k]) delete t[k];
    }
    if (!g.charts.length) delete g.charts;
    return g;
  }
  const typeOf = (g, name) => g.entityTypes.find(t => t.name === name);
  const relationOf = (g, name) => g.relationshipTypes.find(t => t.name === name);

  /** A label as a name for questions: letters, digits and _, and not one there is. */
  function nameOf(label, taken, fallback = "Type") {
    let base = String(label || "").normalize("NFC").replace(/[^\p{L}\p{N}]+/gu, "_").replace(/^[^\p{L}]+|_+$/gu, "").slice(0, 80) || fallback;
    const had = new Set([...taken].map(n => n.toLowerCase()));
    if (!had.has(base.toLowerCase())) return base;
    for (let i = 2; ; i++) if (!had.has(`${base}_${i}`.toLowerCase())) return `${base}_${i}`;
  }
  /** What an entity is called: its title, its key, or the first word it has. */
  function titleOf(g, entity) {
    const t = typeOf(g, entity.type), p = entity.properties || {};
    for (const name of [t && t.title, t && t.key, ...(t ? t.properties.filter(x => ["text", "choice", "integer", "date"].includes(x.type)).map(x => x.name) : [])]) {
      if (name && p[name] !== undefined && p[name] !== null && p[name] !== "") return String(p[name]);
    }
    return "";
  }
  /** The first thing the types lack: `{ list, at, property, why }`, or null. The server refuses the same. */
  function problem(g) {
    const names = new Set();
    for (const which of ["entityTypes", "relationshipTypes"]) {
      for (const [at, t] of g[which].entries()) {
        const bad = (why, property = null) => ({ list: which, at, property, why });
        if (!String(t.label || "").trim()) return bad("no-label");
        if (names.has(t.name.toLowerCase())) return bad("name-twice");
        names.add(t.name.toLowerCase());
        const own = new Set();
        for (const [i, p] of t.properties.entries()) {
          if (!String(p.label || "").trim()) return bad("no-property", i);
          if (own.has(p.name.toLowerCase())) return bad("property-twice", i);
          own.add(p.name.toLowerCase());
          if (p.type === "choice" && !p.options.length) return bad("no-options", i);
        }
      }
    }
    return null;
  }
  /** Which types of relationship may go from one type of entity to another. */
  const between = (g, from, to) => g.relationshipTypes.filter(r => (!r.from.length || r.from.includes(from)) && (!r.to.length || r.to.includes(to)));

  /** A name in a question, in ` when it is no plain word. */
  const quoted = name => (/^[\p{L}_][\p{L}\p{N}_]*$/u.test(name) ? name : "`" + name + "`");
  /** Questions about this very graph, to begin from. */
  function examples(g) {
    const all = [], q = quoted, first = g.entityTypes[0];
    const shown = t => (t && (t.title || t.key || (t.properties[0] || {}).name)) || null;
    if (first) all.push(["The first ones of a type", `MATCH (a:${q(first.name)})\nRETURN a${shown(first) ? `\nORDER BY a.${q(shown(first))}` : ""}\nLIMIT 25`]);
    const r = g.relationshipTypes[0];
    if (r) {
      const from = typeOf(g, r.from[0]) || first, to = typeOf(g, r.to[0]) || first;
      if (from && to) all.push(["Who is related to what", `MATCH (a:${q(from.name)})-[r:${q(r.name)}]->(b:${q(to.name)})\nRETURN a, r, b\nLIMIT 50`]);
      if (from && to) all.push(["How many each has", `MATCH (a:${q(from.name)})-[:${q(r.name)}]->(b)\nRETURN a, count(b) AS total\nORDER BY total DESC\nLIMIT 25`]);
      if (to && shown(to)) all.push(["What is up to three steps away", `MATCH (a:${q(to.name)})-[*1..3]-(b)\nWHERE a.${q(shown(to))} = '…'\nRETURN DISTINCT b\nLIMIT 100`]);
    }
    return all;
  }

  // ------------------------------------------------------------------------------------------------- the chart

  const LENGTH = 130;
  /**
   * Where the entities of a chart stand. `nodes` are `{ id, x, y, held }`, of which those with no place get one beside what they
   * are tied to; `free` says that all of them may move, and otherwise only the new ones do, so that a chart one knows stays as it
   * is when something is added. The same chart always comes out the same.
   */
  function arrange(nodes, links, { free = false } = {}) {
    const at = new Map(nodes.map(n => [n.id, n])), ties = new Map(nodes.map(n => [n.id, []]));
    for (const l of links) if (l.from !== l.to && at.has(l.from) && at.has(l.to)) { ties.get(l.from).push(l.to); ties.get(l.to).push(l.from); }
    const fresh = new Set();
    if (free) for (const n of nodes) if (!n.held) { delete n.x; delete n.y; }
    const placed = n => Number.isFinite(n.x) && Number.isFinite(n.y);
    // Beside what it is tied to, the most tied first; what is tied to nothing goes round the rest.
    let turn = 0;
    const rest = nodes.filter(n => !placed(n)).sort((a, b) => ties.get(b.id).length - ties.get(a.id).length);
    while (rest.length) {
      let i = rest.findIndex(n => ties.get(n.id).some(id => placed(at.get(id))));
      if (i < 0) i = 0;
      const [n] = rest.splice(i, 1), near = ties.get(n.id).map(id => at.get(id)).filter(placed), angle = turn * 2.39996;
      const cx = near.length ? near.reduce((s, k) => s + k.x, 0) / near.length : 0, cy = near.length ? near.reduce((s, k) => s + k.y, 0) / near.length : 0;
      const out = near.length ? LENGTH * (.8 + .06 * (turn % 9)) : LENGTH * .9 * Math.sqrt(turn);
      n.x = cx + Math.cos(angle) * out; n.y = cy + Math.sin(angle) * out;
      fresh.add(n.id);
      turn++;
    }
    const moves = nodes.filter(n => !n.held && (free || fresh.has(n.id)));
    if (!moves.length) return nodes;
    const rounds = nodes.length > 400 ? 60 : nodes.length > 150 ? 140 : 260, pull = links.filter(l => l.from !== l.to && at.has(l.from) && at.has(l.to));
    const push = new Map(moves.map(n => [n.id, [0, 0]]));
    for (let k = 0; k < rounds; k++) {
      const warm = 26 * (1 - k / rounds) + 1;
      for (const f of push.values()) f[0] = f[1] = 0;
      for (const n of moves) {
        const f = push.get(n.id);
        for (const m of nodes) {
          if (m === n) continue;
          let dx = n.x - m.x, dy = n.y - m.y, d = dx * dx + dy * dy;
          if (d < 1) { dx = (n.id < m.id ? -1 : 1) * .7; dy = .7; d = 1; }
          if (d > 640000) continue;
          const s = 15000 / d; f[0] += dx * s * .06; f[1] += dy * s * .06;
        }
        if (nodes.length < 400) { f[0] -= n.x * .004; f[1] -= n.y * .004; }
      }
      for (const l of pull) {
        const a = at.get(l.from), b = at.get(l.to), dx = b.x - a.x, dy = b.y - a.y, d = Math.hypot(dx, dy) || 1;
        // What many are tied to gives them room.
        const many = Math.min(ties.get(l.from).length, 24) + Math.min(ties.get(l.to).length, 24), s = (d - LENGTH - many * 2.5) / d * .09, fa = push.get(l.from), fb = push.get(l.to);
        if (fa) { fa[0] += dx * s; fa[1] += dy * s; }
        if (fb) { fb[0] -= dx * s; fb[1] -= dy * s; }
      }
      for (const n of moves) { const [fx, fy] = push.get(n.id), d = Math.hypot(fx, fy) || 1, s = Math.min(d, warm) / d; n.x += fx * s; n.y += fy * s; }
    }
    // Names stand under the circles: no two entities on one another.
    for (let k = 0; k < 24; k++) {
      let met = false;
      for (const n of moves) for (const m of nodes) {
        if (m === n) continue;
        const dx = n.x - m.x, dy = n.y - m.y;
        if (Math.abs(dx) < 92 && Math.abs(dy) < 56) { met = true; if (Math.abs(dy) / 56 > Math.abs(dx) / 92) n.y += (dy < 0 ? -1 : 1) * (57 - Math.abs(dy)) * (fresh.has(m.id) || free ? .55 : 1); else n.x += (dx < 0 || (dx === 0 && n.id < m.id) ? -1 : 1) * (93 - Math.abs(dx)) * (fresh.has(m.id) || free ? .55 : 1); }
      }
      if (!met) break;
    }
    for (const n of moves) { n.x = Math.round(n.x * 10) / 10; n.y = Math.round(n.y * 10) / 10; }
    return nodes;
  }
  /** The line of each relationship: between the edges of two circles, bent apart where there are several between the same two. */
  function lines(nodes, links, radius = 20) {
    const at = new Map(nodes.map(n => [n.id, n])), many = new Map();
    const pair = l => (l.from < l.to ? `${l.from} ${l.to}` : `${l.to} ${l.from}`);
    for (const l of links) many.set(pair(l), (many.get(pair(l)) || 0) + 1);
    const had = new Map();
    return links.filter(l => at.has(l.from) && at.has(l.to)).map(l => {
      const a = at.get(l.from), b = at.get(l.to), k = pair(l), i = had.get(k) || 0, n = many.get(k);
      had.set(k, i + 1);
      if (a === b) { const r = radius + 26 + i * 14; return { link: l, path: `M${a.x - 9} ${a.y - radius}C${a.x - r} ${a.y - radius - r} ${a.x + r} ${a.y - radius - r} ${a.x + 9} ${a.y - radius - 3}`, x: a.x, y: a.y - radius - r * .8, angle: 0 }; }
      const dx = b.x - a.x, dy = b.y - a.y, d = Math.hypot(dx, dy) || 1, side = l.from < l.to ? 1 : -1, bend = (i - (n - 1) / 2) * 34 * side;
      const mx = (a.x + b.x) / 2 - dy / d * bend, my = (a.y + b.y) / 2 + dx / d * bend;
      const cut = (p, gap) => { const vx = mx - p.x, vy = my - p.y, v = Math.hypot(vx, vy) || 1; return [p.x + vx / v * Math.min(gap, v), p.y + vy / v * Math.min(gap, v)]; };
      const [x1, y1] = cut(a, radius), [x2, y2] = cut(b, radius + 4), f = v => Math.round(v * 10) / 10;
      // Of a curve through a control point, the middle is half way to it.
      const cx = 2 * mx - (x1 + x2) / 2, cy = 2 * my - (y1 + y2) / 2;
      let angle = Math.atan2(y2 - y1, x2 - x1) * 180 / Math.PI;
      if (angle > 90) angle -= 180; else if (angle < -90) angle += 180;
      return { link: l, path: bend ? `M${f(x1)} ${f(y1)}Q${f(cx)} ${f(cy)} ${f(x2)} ${f(y2)}` : `M${f(x1)} ${f(y1)}L${f(x2)} ${f(y2)}`, x: f(mx), y: f(my), angle: f(angle), length: Math.round(d - 2 * radius) };
    });
  }
  /** The box the middles of a chart's entities are in. */
  function box(nodes) {
    if (!nodes.length) return null;
    const x = nodes.map(n => n.x), y = nodes.map(n => n.y), min = a => a.reduce((s, v) => Math.min(s, v), Infinity), max = a => a.reduce((s, v) => Math.max(s, v), -Infinity);
    return { x: min(x), y: min(y), width: max(x) - min(x), height: max(y) - min(y) };
  }
  /**
   * Whose name is written, of `{ id, x, y, width, height }` in the order of who matters most: a name that would stand on another
   * is left out, and so is one that would stand on another's circle, `{ id, x, y, r }`.
   */
  function legible(names, circles = []) {
    const kept = [];
    const covers = (n, c) => c.id !== n.id && Math.hypot(Math.max(0, Math.abs(c.x - n.x) - n.width / 2), Math.max(0, Math.abs(c.y - n.y) - n.height / 2)) < c.r;
    for (const n of names) if (!kept.some(k => Math.abs(k.x - n.x) < (k.width + n.width) / 2 && Math.abs(k.y - n.y) < (k.height + n.height) / 2) && !circles.some(c => covers(n, c))) kept.push(n);
    return new Set(kept.map(n => n.id));
  }
  /** How large each circle is, by id: `wanted`, or less where another stands so near that the two would cover one another. */
  function roomy(nodes, wanted, least) {
    return new Map(nodes.map(n => {
      let near = Infinity;
      for (const o of nodes) if (o !== n) near = Math.min(near, Math.hypot(o.x - n.x, o.y - n.y));
      return [n.id, Math.max(least, Math.min(wanted, near / 2))];
    }));
  }

  // ------------------------------------------------------------------------------------------------- tables

  /** What a file of a table may be written in: what a spreadsheet saves where it is not told to use Unicode. */
  const ENCODINGS = ["utf-8", "windows-1252", "windows-1254", "windows-1250", "windows-1251", "windows-1253", "windows-1256"];
  /**
   * The bytes of a file as text, `{ text, encoding }`, or null when they are no text. What is not UTF-8 is read as the reader's
   * language is written on Windows, until they say which it is.
   */
  function decode(bytes, encoding = null, language = "en") {
    const mark = bytes[0] === 0xff && bytes[1] === 0xfe ? "utf-16le" : bytes[0] === 0xfe && bytes[1] === 0xff ? "utf-16be" : null;
    if (mark) return { text: new TextDecoder(mark).decode(bytes), encoding: mark };
    if (bytes.subarray(0, 65536).includes(0)) return null;
    if (encoding) return { text: new TextDecoder(encoding).decode(bytes), encoding };
    try { return { text: new TextDecoder("utf-8", { fatal: true }).decode(bytes), encoding: "utf-8" }; } catch { /* another one */ }
    const guess = { tr: "windows-1254", ar: "windows-1256" }[String(language).slice(0, 2)] || "windows-1252";
    return { text: new TextDecoder(guess).decode(bytes), encoding: guess };
  }

  /** CSV as rows of texts, by RFC 4180, with whichever of comma, semicolon and tab parts the first line. */
  function csv(text) {
    const t = String(text).replace(/^\ufeff/, ""), head = t.slice(0, t.search(/\r?\n|$/)), mark = [",", ";", "\t"].map(m => [m, head.split(m).length]).sort((a, b) => b[1] - a[1])[0][0];
    const rows = [];
    let row = [], cell = "", quoted = false;
    for (let i = 0; i < t.length; i++) {
      const c = t[i];
      if (quoted) { if (c !== '"') cell += c; else if (t[i + 1] === '"') { cell += '"'; i++; } else quoted = false; }
      else if (c === '"' && cell === "") quoted = true;
      else if (c === mark) { row.push(cell); cell = ""; }
      else if (c === "\n" || c === "\r") { if (c === "\r" && t[i + 1] === "\n") i++; row.push(cell); rows.push(row); row = []; cell = ""; }
      else cell += c;
    }
    if (cell || row.length) { row.push(cell); rows.push(row); }
    const kept = rows.filter(r => r.some(c => c.trim()));
    if (!kept.length) return { columns: [], rows: [] };
    const columns = [];
    for (const c of kept[0]) { const name = c.trim() || `column_${columns.length + 1}`; columns.push(columns.includes(name) ? `${name}_${columns.length + 1}` : name); }
    return { columns, rows: kept.slice(1).map(r => Object.fromEntries(columns.map((c, i) => [c, (r[i] ?? "").trim()]))) };
  }
  /** Rows as CSV. What a spreadsheet would read as a formula is kept a text. */
  function sheet(columns, rows) {
    const cell = v => {
      let s = v === null || v === undefined ? "" : typeof v === "object" ? JSON.stringify(v) : String(v);
      if (typeof v === "string" && /^[=+\-@\t\r]/.test(s)) s = "'" + s;
      return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
    };
    return "\ufeff" + [columns, ...rows].map(r => r.map(cell).join(",")).join("\r\n") + "\r\n";
  }

  /** What type the values of a column are of. */
  function guess(values) {
    const v = values.filter(x => x !== null && x !== undefined && x !== "").slice(0, 500);
    if (!v.length) return "text";
    const all = f => v.every(f), text = x => String(x).trim();
    if (all(x => typeof x === "boolean" || /^(true|false|yes|no)$/i.test(text(x)))) return "yesno";
    // A code that begins with 0 is no number: 007 and 7 are two.
    if (all(x => /^-?(0|[1-9]\d{0,14})$/.test(text(x)))) return "integer";
    if (all(x => /^-?(0|[1-9]\d{0,14})(\.\d+)?$/.test(text(x)))) return "number";
    if (all(x => /^\d{4}-\d\d-\d\d$/.test(text(x)))) return "date";
    if (all(x => /^\d{4}-\d\d-\d\d[T ]\d\d:\d\d/.test(text(x)))) return "datetime";
    if (all(x => /^https?:\/\/\S+$/i.test(text(x)))) return "link";
    return v.some(x => text(x).length > 300) ? "long" : "text";
  }
  /** A table's columns as the properties of a new type. */
  function typeFrom(label, table, taken) {
    const properties = [], names = [];
    for (const c of table.columns) {
      const name = nameOf(c, names, "value");
      names.push(name);
      properties.push({ name, label: table.labels?.[c] || c, type: table.types?.[c] || guess(table.rows.map(r => r[c])), required: false, options: [], column: c });
    }
    // The first column that tells the rows apart, a name before a number.
    const apart = p => { const v = table.rows.map(r => r[p.column]); return ["text", "integer", "choice"].includes(p.type) && v.length > 0 && v.every(x => x !== null && x !== undefined && String(x).trim() !== "") && new Set(v.map(String)).size === v.length; };
    const key = properties.find(p => p.type === "text" && apart(p)) || properties.find(apart);
    const title = properties.find(p => p.type === "text" && /name|title|isim|ad[ıi]?$/i.test(p.name)) || properties.find(p => p.type === "text") || properties[0];
    return { type: { name: nameOf(label, taken), label, title: title ? title.name : null, key: key ? key.name : null, properties: properties.map(({ column, ...p }) => p) }, columns: Object.fromEntries(properties.map(p => [p.name, p.column])) };
  }
  /** A value of a table for a property: a number of milliseconds is a day where the layer has it so. */
  function valueFor(property, value) {
    if (value === undefined || value === null || value === "") return null;
    if (["date", "datetime"].includes(property.type) && typeof value === "number") { const iso = new Date(value).toISOString(); return property.type === "date" ? iso.slice(0, 10) : iso.replace(/\.\d+Z$/, "Z"); }
    return typeof value === "object" && property.type !== "place" ? JSON.stringify(value) : value;
  }
  const valuesFor = (type, columns, row) => Object.fromEntries(type.properties.map(p => [p.name, columns[p.name] ? valueFor(p, row[columns[p.name]]) : null]).filter(([, v]) => v !== null));
  /** Rows as entities of a type. */
  const entitiesFrom = (type, columns, rows) => rows.map(r => ({ type: type.name, properties: valuesFor(type, columns, r) }));
  /** Rows as relationships, each end found by its key. Those with an empty end are left out and counted. */
  function relationsFrom(type, columns, rows, { from, to, fromColumn, toColumn }) {
    const all = [];
    let left = 0;
    for (const r of rows) {
      const a = r[fromColumn], b = r[toColumn];
      if ([a, b].some(v => v === null || v === undefined || String(v).trim() === "")) { left++; continue; }
      all.push({ type: type.name, from: { type: from, key: String(a).trim() }, to: { type: to, key: String(b).trim() }, properties: valuesFor(type, columns, r) });
    }
    return { relations: all, left };
  }

  /** The entities and relationships an answer holds, however deep, each once. */
  function found(rows) {
    const entities = new Map(), relations = new Map();
    const walk = v => {
      if (!v || typeof v !== "object") return;
      if (Array.isArray(v)) { v.forEach(walk); return; }
      if (v.object === "entity") entities.set(v.id, v);
      else if (v.object === "relationship") relations.set(v.id, v);
      else Object.values(v).forEach(walk);
    };
    walk(rows);
    return { entities: [...entities.values()], relations: [...relations.values()] };
  }

  const api = { PROPERTY_TYPES, LENGTH, ENCODINGS, decode, legible, roomy, read, written, typeOf, relationOf, nameOf, titleOf, problem, between, quoted, examples, arrange, lines, box, csv, sheet, guess, typeFrom, valueFor, entitiesFrom, relationsFrom, found, copy };
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaKnowledge = api;
})(typeof self !== "undefined" ? self : this);
