/*
  FeatureSets for Studio's Arcade — ADR-320 condition 4, 2026-12-09 (D-499).

  An ArcGIS Dashboards *data expression* is an Arcade script that returns a FeatureSet: it reads a layer with
  FeatureSetByPortalItem and shapes it with Filter, GroupBy, OrderBy, Top and Distinct, or builds one with
  FeatureSet(json). Written from the public function reference (developers.arcgis.com/arcade/function-reference/
  featureset_functions and portal_functions), never from an Esri script (CLAUDE.md §5).

  <b>No request is made here.</b> arcade.js stays an engine with no network (ADR-313). FeatureSetByPortalItem asks the
  caller's `featureSets` for the layer; when the caller has not fetched it yet, it throws `FeatureSetNeeded`, the caller
  fetches it — with the viewer's own token, through the layer's own query, at most RECORD_CAP records — and runs the
  script again. `runDataExpression` does that loop. Everything after the fetch runs in the page over the fetched
  features, so a FeatureSet is bounded by the cap, and a result built from a capped layer says so (`truncated`).

  <b>Pushed down, since 2026-12-10 (D-536).</b> When the caller says it can answer them (`featureSets.pushDown`, as the
  dashboard's runner does), a layer read by FeatureSetByPortalItem is not read at once: `Filter` with SQL that names no
  variable becomes the layer query's `where`, `GroupBy` over plain fields with statistics of plain fields becomes one
  statistics query (`groupByFieldsForStatistics`, `outStatistics`) and `Count` a `returnCountOnly` query, each over the
  whole layer rather than the first RECORD_CAP records — what ArcGIS does with a GroupBy (ADR-320 condition 4). The rest
  reads the layer's features, filtered where Filter was pushed, as before. INFERRED (ADR-320 §7): a COUNT of `1`, `*`
  or the object id counts the rows; a statistic over an SQL expression, a group over one, or Filter with `@variables`
  is not pushed and runs in the page as before.

  INFERRED where the reference leaves a choice (ADR-320 §7): a group's or a distinct row's ROW__ID is its position,
  from 1, in the order of its group values; groups are ordered by their values, ascending, before any OrderBy; the
  standard deviation and variance are the sample ones; Filter's SQL is the subset `sqlTest` reads.

  Since 2026-12-10 (D-476) also a form's: `$map` and `$layer`, FeatureSetByName, FeatureSetById and
  FeatureSetByRelationshipName, read the same way — the editing card lends the layers of its web map — and the
  FeatureSet overloads of Intersects, Contains and Within over arcade.js's planar relations.

  One global, GraticulaArcadeFeatureSets, because Studio's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  /** How many records one FeatureSetByPortalItem reads, at most (INFERRED; said in the widget when reached). */
  const RECORD_CAP = 5000;

  /** The caller has not fetched this layer yet: `request` says which, and with which fields. */
  class FeatureSetNeeded extends Error {
    constructor(request) {
      super("A FeatureSet must be fetched before this expression can run.");
      this.name = "FeatureSetNeeded";
      this.request = request;
    }
  }

  // ------------------------------------------------------------------------------------------------ SQL

  /**
   * A where clause or a SQL expression, read into a tree. The subset a dashboard's data expressions and selections use:
   * literals (numbers, 'text', NULL, TRUE, FALSE, DATE '…', TIMESTAMP '…', CURRENT_DATE, CURRENT_TIMESTAMP), field
   * names (plain or "quoted"), @variables, + - * / ||, = <> != < <= > >=, AND OR NOT, [NOT] IN (…), [NOT] BETWEEN,
   * [NOT] LIKE … [ESCAPE …], IS [NOT] NULL, and UPPER, LOWER, TRIM, CHAR_LENGTH, COALESCE, ABS, ROUND, FLOOR, CEILING.
   */
  function sqlParse(text) {
    const src = String(text ?? "");
    const tokens = [];
    let i = 0;
    while (i < src.length) {
      const c = src[i];
      if (/\s/.test(c)) { i++; continue; }
      if (c === "'") {
        let out = ""; i++;
        for (;;) {
          if (i >= src.length) throw new Error("A text value in the SQL is not closed.");
          if (src[i] === "'") { if (src[i + 1] === "'") { out += "'"; i += 2; continue; } i++; break; }
          out += src[i++];
        }
        tokens.push({ k: "str", v: out });
        continue;
      }
      if (c === '"') {
        const end = src.indexOf('"', i + 1);
        if (end < 0) throw new Error("A quoted name in the SQL is not closed.");
        tokens.push({ k: "id", v: src.slice(i + 1, end) }); i = end + 1; continue;
      }
      const num = /^(\d+\.?\d*(?:[eE][+-]?\d+)?|\.\d+(?:[eE][+-]?\d+)?)/.exec(src.slice(i));
      if (num) { tokens.push({ k: "num", v: Number(num[1]) }); i += num[1].length; continue; }
      const word = /^@?[\p{L}_][\p{L}\p{N}_.]*/u.exec(src.slice(i)); // letters of any script, as the server reads them
      if (word) { tokens.push({ k: word[0][0] === "@" ? "var" : "id", v: word[0][0] === "@" ? word[0].slice(1) : word[0] }); i += word[0].length; continue; }
      const op = ["<>", "!=", "<=", ">=", "||", "=", "<", ">", "+", "-", "*", "/", "(", ")", ","].find(o => src.startsWith(o, i));
      if (!op) throw new Error(`The SQL has a character it cannot read: '${c}'.`);
      tokens.push({ k: "op", v: op }); i += op.length;
    }
    let at = 0;
    const peek = () => tokens[at] || { k: "end" };
    const isWord = (t, w) => t.k === "id" && t.v.toUpperCase() === w;
    const takeWord = w => { if (isWord(peek(), w)) { at++; return true; } return false; };
    const takeOp = o => { const t = peek(); if (t.k === "op" && t.v === o) { at++; return true; } return false; };
    const expectOp = o => { if (!takeOp(o)) throw new Error(`The SQL expected '${o}'.`); };

    const or = () => { let l = and(); while (takeWord("OR")) l = { t: "or", l, r: and() }; return l; };
    const and = () => { let l = not(); while (takeWord("AND")) l = { t: "and", l, r: not() }; return l; };
    const not = () => (takeWord("NOT") ? { t: "not", e: not() } : predicate());
    const predicate = () => {
      const l = additive();
      if (takeWord("IS")) { const negate = takeWord("NOT"); if (!takeWord("NULL")) throw new Error("The SQL expected NULL after IS."); return { t: "isnull", e: l, negate }; }
      const negate = takeWord("NOT");
      if (takeWord("IN")) {
        expectOp("("); const items = [additive()]; while (takeOp(",")) items.push(additive()); expectOp(")");
        return { t: "in", e: l, items, negate };
      }
      if (takeWord("BETWEEN")) { const lo = additive(); if (!takeWord("AND")) throw new Error("The SQL expected AND in BETWEEN."); return { t: "between", e: l, lo, hi: additive(), negate }; }
      if (takeWord("LIKE")) { const pat = additive(); const esc = takeWord("ESCAPE") ? additive() : null; return { t: "like", e: l, pat, esc, negate }; }
      if (negate) throw new Error("The SQL has a NOT it cannot place.");
      const t = peek();
      if (t.k === "op" && ["=", "<>", "!=", "<", "<=", ">", ">="].includes(t.v)) { at++; return { t: "cmp", op: t.v === "!=" ? "<>" : t.v, l, r: additive() }; }
      return l;
    };
    const additive = () => {
      let l = term();
      for (;;) {
        const t = peek();
        if (t.k === "op" && ["+", "-", "||"].includes(t.v)) { at++; l = { t: "arith", op: t.v, l, r: term() }; } else return l;
      }
    };
    const term = () => {
      let l = unary();
      for (;;) {
        const t = peek();
        if (t.k === "op" && ["*", "/"].includes(t.v)) { at++; l = { t: "arith", op: t.v, l, r: unary() }; } else return l;
      }
    };
    const unary = () => (takeOp("-") ? { t: "neg", e: unary() } : primary());
    const primary = () => {
      const t = peek();
      if (t.k === "num" || t.k === "str") { at++; return { t: "lit", v: t.v }; }
      if (t.k === "var") { at++; return { t: "var", name: t.v }; }
      if (takeOp("(")) { const e = or(); expectOp(")"); return e; }
      if (t.k === "id") {
        const upper = t.v.toUpperCase();
        if (upper === "NULL") { at++; return { t: "lit", v: null }; }
        if (upper === "TRUE" || upper === "FALSE") { at++; return { t: "lit", v: upper === "TRUE" ? 1 : 0 }; }
        if (upper === "CURRENT_TIMESTAMP" || upper === "CURRENT_DATE") { at++; return { t: "now", date: upper === "CURRENT_DATE" }; }
        if ((upper === "DATE" || upper === "TIMESTAMP") && tokens[at + 1] && tokens[at + 1].k === "str") {
          at += 2;
          const ms = Date.parse(tokens[at - 1].v.trim().replace(" ", "T"));
          if (!Number.isFinite(ms)) throw new Error(`The SQL date '${tokens[at - 1].v}' cannot be read.`);
          return { t: "lit", v: ms, date: true };
        }
        at++;
        if (takeOp("(")) {
          const args = [];
          if (!takeOp(")")) { args.push(or()); while (takeOp(",")) args.push(or()); expectOp(")"); }
          return { t: "fn", name: upper, args };
        }
        return { t: "field", name: t.v };
      }
      throw new Error("The SQL ends where a value was expected.");
    };
    const tree = or();
    if (at < tokens.length) throw new Error(`The SQL has something it cannot read after '${tokens[at - 1] ? tokens[at - 1].v : ""}'.`);
    return tree;
  }

  const sqlCache = new Map();
  function sqlTree(text) {
    const key = String(text ?? "");
    if (!sqlCache.has(key)) { if (sqlCache.size > 500) sqlCache.clear(); sqlCache.set(key, sqlParse(key)); }
    return sqlCache.get(key);
  }

  /**
   * A SQL expression's value for one row. `get(name)` answers a field's value (dates as epoch milliseconds), `vars`
   * the @variables. Comparisons with NULL are unknown (null), as SQL's are.
   */
  function sqlValue(node, get, vars = {}) {
    const v = n => sqlValue(n, get, vars);
    switch (node.t) {
      case "lit": return node.v;
      case "now": { const d = new Date(); if (node.date) d.setHours(0, 0, 0, 0); return d.getTime(); }
      case "field": return get(node.name);
      case "var": {
        const key = Object.keys(vars).find(k => k.toLowerCase() === node.name.toLowerCase());
        if (key === undefined) throw new Error(`The SQL names @${node.name}, which the expression does not define.`);
        return vars[key];
      }
      case "neg": { const x = v(node.e); return x === null ? null : -Number(x); }
      case "arith": {
        const a = v(node.l), b = v(node.r);
        if (a === null || b === null) return null;
        if (node.op === "||") return String(a) + String(b);
        if (node.op === "+") return typeof a === "string" || typeof b === "string" ? String(a) + String(b) : Number(a) + Number(b);
        if (node.op === "-") return Number(a) - Number(b);
        if (node.op === "*") return Number(a) * Number(b);
        return Number(b) === 0 ? null : Number(a) / Number(b);
      }
      case "cmp": {
        const a = v(node.l), b = v(node.r);
        if (a === null || b === null) return null;
        const c = compare(a, b);
        return { "=": c === 0, "<>": c !== 0, "<": c < 0, "<=": c <= 0, ">": c > 0, ">=": c >= 0 }[node.op];
      }
      case "and": { const a = v(node.l), b = v(node.r); if (a === false || b === false) return false; return a === null || b === null ? null : true; }
      case "or": { const a = v(node.l), b = v(node.r); if (a === true || b === true) return true; return a === null || b === null ? null : false; }
      case "not": { const a = v(node.e); return a === null ? null : !truthy(a); }
      case "isnull": { const isNull = v(node.e) === null; return node.negate ? !isNull : isNull; }
      case "in": {
        const a = v(node.e);
        if (a === null) return null;
        const hit = node.items.some(n => { const b = v(n); return b !== null && compare(a, b) === 0; });
        return node.negate ? !hit : hit;
      }
      case "between": {
        const a = v(node.e), lo = v(node.lo), hi = v(node.hi);
        if (a === null || lo === null || hi === null) return null;
        const inside = compare(a, lo) >= 0 && compare(a, hi) <= 0;
        return node.negate ? !inside : inside;
      }
      case "like": {
        const a = v(node.e), pat = v(node.pat);
        if (a === null || pat === null) return null;
        const esc = node.esc ? String(v(node.esc)) : null;
        let re = "";
        const p = String(pat);
        for (let k = 0; k < p.length; k++) {
          const ch = p[k];
          if (esc && ch === esc && k + 1 < p.length) { re += p[++k].replace(/[.*+?^${}()|[\]\\]/g, "\\$&"); continue; }
          re += ch === "%" ? ".*" : ch === "_" ? "." : ch.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
        }
        const hit = new RegExp(`^${re}$`, "s").test(String(a));
        return node.negate ? !hit : hit;
      }
      case "fn": {
        const args = node.args.map(v);
        const x = args[0];
        switch (node.name) {
          case "UPPER": return x === null ? null : String(x).toUpperCase();
          case "LOWER": return x === null ? null : String(x).toLowerCase();
          case "TRIM": return x === null ? null : String(x).trim();
          case "CHAR_LENGTH": case "LENGTH": case "LEN": return x === null ? null : String(x).length;
          case "COALESCE": return args.find(a => a !== null) ?? null;
          case "ABS": return x === null ? null : Math.abs(Number(x));
          case "ROUND": { if (x === null) return null; const f = 10 ** (Number(args[1]) || 0); return Math.round(Number(x) * f) / f; }
          case "FLOOR": return x === null ? null : Math.floor(Number(x));
          case "CEILING": case "CEIL": return x === null ? null : Math.ceil(Number(x));
          default: throw new Error(`The SQL function ${node.name} is not one Studio reads.`);
        }
      }
      default: throw new Error("The SQL could not be read.");
    }
  }

  const truthy = x => x === true || (typeof x === "number" && x !== 0);

  function compare(a, b) {
    if (typeof a === "number" && typeof b === "number") return a === b ? 0 : a < b ? -1 : 1;
    if (typeof a === "number" && typeof b === "string" && b.trim() !== "" && Number.isFinite(Number(b))) return compare(a, Number(b));
    if (typeof b === "number" && typeof a === "string" && a.trim() !== "" && Number.isFinite(Number(a))) return compare(Number(a), b);
    const x = String(a), y = String(b);
    return x === y ? 0 : x < y ? -1 : 1;
  }

  /** Whether a row passes a where clause: true only when the clause is true (unknown is not). */
  function sqlTest(where, get, vars = {}) {
    const text = String(where ?? "").trim();
    if (!text || text === "1=1") return true;
    return sqlValue(sqlTree(text), get, vars) === true;
  }

  // ------------------------------------------------------------------------------------------------ the extension

  function install(A) {
    const { builtin, arity, ArcadeError, NotBuiltFunction, ArcDict, ArcFeature, ArcDate, ArcFunction, typeOf, toText, toNumber, NO_NETWORK } = A;

    /** A FeatureSet held in the page: its fields and its features, and whether a cap cut what it was read from. */
    class ArcFeatureSet {
      constructor(fields, features, geometryType = null, truncated = false) {
        this.fields = fields;
        this.features = features;
        this.geometryType = geometryType;
        this.truncated = truncated;
      }
      get arcadeType() { return "FeatureSet"; }
      arcadeItems() { return this.features.slice(); }
    }
    class ArcPortal {
      constructor(url) { this.url = url; }
      get arcadeType() { return "Portal"; }
    }
    const isFS = v => v instanceof ArcFeatureSet;
    const firstFS = args => args.length > 0 && isFS(args[0]);

    const DATE_TYPES = new Set(["esriFieldTypeDate", "esriFieldTypeTimestampOffset"]);

    /** A REST feature (`{attributes, geometry}`) as an Arcade Feature, its date fields as Dates. */
    function featureOf(json, fields, zone) {
      const attrs = {};
      const a = (json && json.attributes) || {};
      for (const f of fields) {
        const key = Object.keys(a).find(k => k.toLowerCase() === f.name.toLowerCase());
        let value = key === undefined ? null : a[key];
        if (value !== null && DATE_TYPES.has(f.type) && Number.isFinite(Number(value))) value = new ArcDate(Number(value), zone);
        attrs[f.name] = value === undefined ? null : value;
      }
      return new ArcFeature(attrs, json && json.geometry ? new A.ArcGeometry(json.geometry) : null, true);
    }

    /** A row's value as SQL reads it: Dates as epoch milliseconds. */
    const sqlGet = feature => name => {
      const v = feature.attributes.get(name);
      return v instanceof ArcDate ? v.ms : v === undefined ? null : v;
    };

    const variablesOf = interpreter => {
      const out = {};
      for (const frame of interpreter.frames) for (const [k, v] of frame.names) {
        if (v === null || typeof v === "number" || typeof v === "string" || typeof v === "boolean") out[k] = v;
        else if (v instanceof ArcDate) out[k] = v.ms;
      }
      return out;
    };

    // ---- reading a layer

    builtin("Portal", (_, args) => { arity("Portal", args, 1); return new ArcPortal(toText(args[0])); });

    builtin("FeatureSetByPortalItem", (interpreter, args) => {
      arity("FeatureSetByPortalItem", args, 2, 5);
      const source = interpreter.featureSets;
      if (!source) throw new NotBuiltFunction(`The Arcade function FeatureSetByPortalItem is not built in Studio's form engine: ${NO_NETWORK}.`, interpreter.line);
      if (!(args[0] instanceof ArcPortal)) throw new ArcadeError(`FeatureSetByPortalItem takes a Portal first; a ${typeOf(args[0])} was given.`, interpreter.line);
      const fields = args.length > 3 && Array.isArray(args[3]) ? args[3].map(toText) : ["*"];
      const request = { portal: args[0].url, itemId: toText(args[1]), layerId: args.length > 2 && args[2] !== null ? toNumber(args[2]) : 0,
        fields, geometry: args.length > 4 ? args[4] === true : true };
      // D-536: read when first looked at, so Filter, GroupBy and Count can become the layer's own queries.
      if (source.pushDown) return new ArcLazyFeatureSet({ ...request, where: null }, source, interpreter.zone);
      const got = source(request);
      if (!got) throw new FeatureSetNeeded(request);
      const wanted = fields.includes("*") ? got.fields : got.fields.filter(f => fields.some(n => n.toLowerCase() === f.name.toLowerCase()) || f.type === "esriFieldTypeOID");
      return new ArcFeatureSet(wanted, got.features.map(j => featureOf(j, wanted, interpreter.zone)), got.geometryType || null, !!got.truncated);
    });

    /** FeatureSet(json): a FeatureSet from a dictionary or its JSON text — `{fields, geometryType, features}`. */
    builtin("FeatureSet", (interpreter, args) => {
      arity("FeatureSet", args, 1);
      let json = args[0];
      if (typeof json === "string") {
        try { json = JSON.parse(json); } catch { throw new ArcadeError("FeatureSet takes a FeatureSet's JSON; this text is not JSON.", interpreter.line); }
      } else if (json instanceof ArcDict) json = A.toJson(json);
      else throw new ArcadeError(`FeatureSet takes a dictionary or its JSON text; a ${typeOf(json)} was given.`, interpreter.line);
      const fields = (json.fields || []).filter(f => f && typeof f.name === "string").map(f => ({ name: f.name, type: f.type || "esriFieldTypeString", alias: f.alias || f.name }));
      const features = (json.features || []).map(f => {
        const attributes = { ...((f && f.attributes) || {}) };
        // A date written as text by Text() is read back as a date when its field says so.
        for (const fd of fields) if (DATE_TYPES.has(fd.type) && typeof attributes[fd.name] === "string") { const ms = Date.parse(attributes[fd.name]); if (Number.isFinite(ms)) attributes[fd.name] = ms; }
        return featureOf({ attributes, geometry: f && f.geometry }, fields, interpreter.zone);
      });
      return new ArcFeatureSet(fields, features, json.geometryType || null);
    });

    // ---- shaping one

    /** A FeatureSet the caller reads by a query of its own (D-536): FeatureSetByPortalItem's, perhaps filtered. */
    const plannable = (fs, interpreter) => fs instanceof ArcLazyFeatureSet && !fs.loaded && fs.request && fs.request.itemId !== undefined
      && !fs.request.statistics && !fs.request.countOnly && interpreter.featureSets && interpreter.featureSets.pushDown;

    /** A pushed-down query's answer, or FeatureSetNeeded until the caller has fetched it. */
    const askFor = (interpreter, request) => {
      const got = interpreter.featureSets(request);
      if (!got) throw new FeatureSetNeeded(request);
      if (got.error) throw new ArcadeError(`The layer this expression reads could not be read: ${got.error}`, interpreter.line);
      return got;
    };

    const PLAIN_FIELD = /^[\p{L}_][\p{L}\p{N}_]*$/u;

    /**
     * D-536: the SQL with each @variable written as the literal it holds, so a Filter that names variables can still become
     * the layer query's where. A text is quoted with its quotes doubled, a finite number written as it is, null as NULL; a
     * date, a boolean or a variable the script does not define answers null, and the Filter runs in the page as before
     * (INFERRED: how the layer's SQL reads a date literal from Arcade is not said). An @ inside a quoted text or name is left.
     */
    const bindVariables = (where, interpreter) => {
      const raw = new Map();
      for (const frame of interpreter.frames) for (const [k, v] of frame.names) raw.set(k.toLowerCase(), v);
      let out = "";
      for (let i = 0; i < where.length;) {
        const c = where[i];
        if (c === "'" || c === '"') {
          let j = i + 1;
          for (; j < where.length; j++) {
            if (where[j] === c) { if (where[j + 1] === c) { j++; continue; } break; }
          }
          out += where.slice(i, j + 1);
          i = j + 1;
          continue;
        }
        const named = c === "@" ? /^@([A-Za-z_][A-Za-z0-9_]*)/.exec(where.slice(i)) : null;
        if (!named) { out += c; i++; continue; }
        const key = named[1].toLowerCase();
        if (!raw.has(key)) return null;
        const v = raw.get(key);
        if (v === null) out += "NULL";
        else if (typeof v === "string") out += `'${v.replace(/'/g, "''")}'`;
        else if (typeof v === "number" && Number.isFinite(v)) out += String(v);
        else return null;
        i += named[0].length;
      }
      return out;
    };

    builtin("Filter", (interpreter, args) => {
      arity("Filter", args, 2);
      const fs = args[0];
      const where = toText(args[1]);
      // D-536: SQL naming no variable becomes the layer query's where, so the cap applies after it, not before.
      // And SQL naming variables of text or number, written as literals (D-536).
      const bound = plannable(fs, interpreter) ? (where.includes("@") ? bindVariables(where, interpreter) : where) : null;
      if (bound !== null) {
        const both = fs.request.where ? `(${fs.request.where}) AND (${bound})` : bound;
        return new ArcLazyFeatureSet({ ...fs.request, where: both }, fs.source, fs.zone);
      }
      const vars = variablesOf(interpreter);
      try {
        return new ArcFeatureSet(fs.fields, fs.features.filter(f => sqlTest(where, sqlGet(f), vars)), fs.geometryType, fs.truncated);
      } catch (e) {
        // A layer still to be fetched, or one that failed, is the caller's to handle, not an SQL error (D-536).
        if (e instanceof FeatureSetNeeded || (e && e.failedLayer)) throw e;
        throw new ArcadeError(`Filter: ${e.message}`, interpreter.line);
      }
    }, firstFS);

    /** `field`, `field ASC`, `a DESC, b` — stable, nulls first ascending (INFERRED). */
    builtin("OrderBy", (interpreter, args) => {
      arity("OrderBy", args, 2);
      const fs = args[0];
      const keys = toText(args[1]).split(",").map(p => p.trim()).filter(Boolean).map(p => {
        const [name, way] = p.split(/\s+/);
        return { name, desc: /^desc$/i.test(way || "") };
      });
      const order = fs.features.map((f, i) => ({ f, i }));
      order.sort((x, y) => {
        for (const k of keys) {
          const a = sqlGet(x.f)(k.name), b = sqlGet(y.f)(k.name);
          const c = a === b ? 0 : a === null ? -1 : b === null ? 1 : compare(a, b);
          if (c) return k.desc ? -c : c;
        }
        return x.i - y.i;
      });
      return new ArcFeatureSet(fs.fields, order.map(o => o.f), fs.geometryType, fs.truncated);
    }, firstFS);

    builtin("Top", (_, args) => {
      arity("Top", args, 2);
      const fs = args[0];
      return new ArcFeatureSet(fs.fields, fs.features.slice(0, Math.max(0, Math.trunc(toNumber(args[1])))), fs.geometryType, fs.truncated);
    }, firstFS);

    builtin("First", (_, args) => { arity("First", args, 1); return args[0].features[0] || null; }, firstFS);
    builtin("Count", (interpreter, args) => {
      arity("Count", args, 1);
      // D-536: the layer counts its own rows, all of them.
      if (plannable(args[0], interpreter)) {
        const got = askFor(interpreter, { ...args[0].request, fields: ["*"], geometry: false, countOnly: true });
        if (typeof got.count === "number") return got.count;
      }
      return args[0].features.length;
    }, firstFS);

    /** A group-by or distinct field: a name, or `{name, expression}` whose expression is SQL. */
    function columnsOf(given, interpreter, what) {
      const items = Array.isArray(given) ? given : [given];
      return items.map(x => {
        if (typeof x === "string") return { name: x, expression: x };
        if (x instanceof ArcDict) return { name: toText(x.get("name")), expression: toText(x.get("expression") ?? x.get("name")) };
        throw new ArcadeError(`${what} takes field names or {name, expression} dictionaries; a ${typeOf(x)} was given.`, interpreter.line);
      });
    }

    const typeOfColumn = (fs, col, values) => {
      const field = fs.fields.find(f => f.name.toLowerCase() === col.expression.toLowerCase());
      if (field) return field.type;
      return values.every(v => v === null || typeof v === "number") ? "esriFieldTypeDouble" : "esriFieldTypeString";
    };

    /** Rows of grouped values, ordered by those values; each answers its key values and its members. */
    function groupsOf(fs, cols, interpreter) {
      const vars = variablesOf(interpreter);
      const groups = new Map();
      for (const f of fs.features) {
        const values = cols.map(c => sqlValue(sqlTree(c.expression), sqlGet(f), vars));
        const key = JSON.stringify(values);
        if (!groups.has(key)) groups.set(key, { values, members: [] });
        groups.get(key).members.push(f);
      }
      return [...groups.values()].sort((a, b) => {
        for (let k = 0; k < cols.length; k++) {
          const x = a.values[k], y = b.values[k];
          const c = x === y ? 0 : x === null ? -1 : y === null ? 1 : compare(x, y);
          if (c) return c;
        }
        return 0;
      });
    }

    const STATISTICS = ["COUNT", "SUM", "MIN", "MAX", "AVG", "STDEV", "VAR"];

    function statistic(kind, values) {
      const present = values.filter(v => v !== null && v !== undefined);
      if (kind === "COUNT") return present.length;
      if (!present.length) return null;
      if (kind === "MIN" || kind === "MAX") return present.reduce((a, b) => (compare(a, b) <= 0 ? (kind === "MIN" ? a : b) : (kind === "MIN" ? b : a)));
      const nums = present.map(Number).filter(Number.isFinite);
      const sum = nums.reduce((a, b) => a + b, 0);
      if (kind === "SUM") return sum;
      if (kind === "AVG") return nums.length ? sum / nums.length : null;
      if (nums.length < 2) return null;
      const mean = sum / nums.length;
      const variance = nums.reduce((t, n) => t + (n - mean) ** 2, 0) / (nums.length - 1);
      return kind === "VAR" ? variance : Math.sqrt(variance);
    }

    builtin("GroupBy", (interpreter, args) => {
      arity("GroupBy", args, 3);
      const fs = args[0];
      const cols = columnsOf(args[1], interpreter, "GroupBy");
      const stats = (Array.isArray(args[2]) ? args[2] : [args[2]]).map(d => {
        if (!(d instanceof ArcDict)) throw new ArcadeError(`GroupBy's statistics are {name, expression, statistic} dictionaries; a ${typeOf(d)} was given.`, interpreter.line);
        const kind = toText(d.get("statistic")).toUpperCase();
        if (!STATISTICS.includes(kind)) throw new ArcadeError(`GroupBy: '${toText(d.get("statistic"))}' is not one of ${STATISTICS.join(", ")}.`, interpreter.line);
        return { name: toText(d.get("name")), expression: toText(d.get("expression")), kind };
      });
      const vars = variablesOf(interpreter);
      // D-536: plain fields grouped and summarised by the layer itself, over every feature.
      const pushable = plannable(fs, interpreter)
        && cols.every(c => PLAIN_FIELD.test(c.expression))
        && stats.every(s => PLAIN_FIELD.test(s.expression) || (s.kind === "COUNT" && /^(1|\*)$/.test(s.expression.trim())));
      if (pushable) {
        const got = askFor(interpreter, { ...fs.request, fields: ["*"], geometry: false, statistics: {
          groupBy: cols.map(c => c.expression),
          outStatistics: stats.map(s => ({ statisticType: s.kind === "STDEV" ? "stddev" : s.kind.toLowerCase(),
            onStatisticField: PLAIN_FIELD.test(s.expression) ? s.expression : null, outStatisticFieldName: s.name })),
        } });
        const read = (attributes, name) => {
          const key = Object.keys(attributes || {}).find(k => k.toLowerCase() === String(name).toLowerCase());
          return key === undefined ? null : attributes[key];
        };
        const fieldOf = name => (got.fields || []).find(f => f.name.toLowerCase() === String(name).toLowerCase());
        const grouped = (got.features || []).map(f => ({ values: cols.map(c => read(f.attributes, c.expression)), attributes: f.attributes }))
          .sort((a, b) => {
            for (let k = 0; k < cols.length; k++) {
              const x = a.values[k], y = b.values[k];
              const c = x === y ? 0 : x === null ? -1 : y === null ? 1 : compare(x, y);
              if (c) return c;
            }
            return 0;
          });
        const rows = grouped.map((g, i) => {
          const attrs = { ROW__ID: i + 1 };
          cols.forEach((c, k) => { attrs[c.name] = g.values[k]; });
          for (const s of stats) attrs[s.name] = read(g.attributes, s.name);
          return attrs;
        });
        const fields = [...cols.map(c => ({ name: c.name, type: (fieldOf(c.expression) || {}).type || "esriFieldTypeString", alias: c.name })),
          ...stats.map(s => ({ name: s.name, type: s.kind === "COUNT" ? "esriFieldTypeInteger"
            : (s.kind === "MIN" || s.kind === "MAX") ? (fieldOf(s.expression) || {}).type || "esriFieldTypeDouble" : "esriFieldTypeDouble", alias: s.name })),
          { name: "ROW__ID", type: "esriFieldTypeOID", alias: "ROW__ID" }];
        return new ArcFeatureSet(fields, rows.map(r => featureOf({ attributes: r }, fields, interpreter.zone)), null, false);
      }
      const groups = groupsOf(fs, cols, interpreter);
      const rows = groups.map((g, i) => {
        const attrs = { ROW__ID: i + 1 };
        cols.forEach((c, k) => { attrs[c.name] = g.values[k]; });
        for (const s of stats) attrs[s.name] = statistic(s.kind, g.members.map(f => sqlValue(sqlTree(s.expression), sqlGet(f), vars)));
        return attrs;
      });
      const fields = [...cols.map(c => ({ name: c.name, type: typeOfColumn(fs, c, rows.map(r => r[c.name])), alias: c.name })),
        ...stats.map(s => ({ name: s.name, type: s.kind === "COUNT" ? "esriFieldTypeInteger" : (s.kind === "MIN" || s.kind === "MAX") ? typeOfColumn(fs, s, rows.map(r => r[s.name])) : "esriFieldTypeDouble", alias: s.name })),
        { name: "ROW__ID", type: "esriFieldTypeOID", alias: "ROW__ID" }];
      return new ArcFeatureSet(fields, rows.map(r => featureOf({ attributes: r }, fields, interpreter.zone)), null, fs.truncated);
    }, firstFS);

    builtin("Distinct", (interpreter, args) => {
      arity("Distinct", args, 2);
      const fs = args[0];
      const cols = columnsOf(args[1], interpreter, "Distinct");
      const groups = groupsOf(fs, cols, interpreter);
      const rows = groups.map((g, i) => {
        const attrs = { ROW__ID: i + 1 };
        cols.forEach((c, k) => { attrs[c.name] = g.values[k]; });
        return attrs;
      });
      const fields = [...cols.map(c => ({ name: c.name, type: typeOfColumn(fs, c, rows.map(r => r[c.name])), alias: c.name })),
        { name: "ROW__ID", type: "esriFieldTypeOID", alias: "ROW__ID" }];
      return new ArcFeatureSet(fields, rows.map(r => featureOf({ attributes: r }, fields, interpreter.zone)), null, fs.truncated);
    }, firstFS);

    // ---- a statistic of one

    for (const [name, kind] of [["Sum", "SUM"], ["Average", "AVG"], ["Mean", "AVG"], ["Min", "MIN"], ["Max", "MAX"], ["Stdev", "STDEV"], ["Variance", "VAR"]]) {
      builtin(name, (interpreter, args) => {
        arity(name, args, 2);
        const fs = args[0];
        const vars = variablesOf(interpreter);
        if (args[1] instanceof ArcFunction) return statistic(kind, fs.features.map(f => toNumber(interpreter.invoke(args[1], [f]))));
        const expr = toText(args[1]);
        return statistic(kind, fs.features.map(f => sqlValue(sqlTree(expr), sqlGet(f), vars)));
      }, firstFS);
    }

    // ---- a form's FeatureSets: $layer, $map, FeatureSetByName, FeatureSetById, FeatureSetByRelationshipName (D-476)
    //
    // The form calculation and constraint profiles give `$layer` (the layer being edited), `$map` (its web map's layers)
    // and the feature's relationships (developers.arcgis.com/arcade/profiles/form-calculation). As for dashboards, no
    // request is made here: each is a FeatureSet whose features are read the first time an expression looks at them,
    // from the caller's `featureSets`; when the caller has not fetched it yet, `FeatureSetNeeded` says which, the caller
    // fetches it (the editing card, webmap-form-featuresets.js) and evaluates the form again.

    /**
     * `$map` (kind "map"): the web map's layers, which FeatureSetByName and FeatureSetById read from. `$datastore`
     * (kind "datastore", 2026-12-10): the layers and tables of the feature service `$feature` comes from, by their names
     * and ids in the service (developers.arcgis.com/arcade/profiles/form-calculation and /popup).
     */
    class ArcFeatureSetCollection {
      constructor(kind = "map") { this.kind = kind; }
      get arcadeType() { return "FeatureSetCollection"; }
    }

    /** A FeatureSet read when first looked at: from `source(request)`, or `FeatureSetNeeded` until it has been fetched. */
    class ArcLazyFeatureSet extends ArcFeatureSet {
      constructor(request, source, zone) {
        super([], [], null, false);
        this.request = request;
        this.source = source;
        this.zone = zone;
        this.loaded = null;
      }
      load() {
        if (this.loaded) return this.loaded;
        const got = this.source ? this.source(this.request) : null;
        if (!got) throw new FeatureSetNeeded(this.request);
        if (got.error) {
          const failed = new ArcadeError(`The layer this expression reads could not be read: ${got.error}`);
          failed.failedLayer = got.title || this.request.title || this.request.name || "this layer";
          throw failed;
        }
        const wanted = this.request.fields && !this.request.fields.includes("*")
          ? got.fields.filter(f => this.request.fields.some(n => n.toLowerCase() === f.name.toLowerCase()) || f.type === "esriFieldTypeOID")
          : got.fields;
        this.loaded = { fields: wanted, features: got.features.map(j => featureOf(this.request.geometry === false ? { attributes: j.attributes } : j, wanted, this.zone)),
          geometryType: got.geometryType || null, truncated: !!got.truncated };
        return this.loaded;
      }
      get fields() { return this.load().fields; }
      set fields(_) { /* read from the source */ }
      get features() { return this.load().features; }
      set features(_) { /* read from the source */ }
      get geometryType() { return this.load().geometryType; }
      set geometryType(_) { /* read from the source */ }
      get truncated() { return this.load().truncated; }
      set truncated(_) { /* read from the source */ }
    }

    const fieldList = given => (Array.isArray(given) ? given.map(toText) : ["*"]);
    const needsSource = (interpreter, fn) => {
      if (!interpreter.featureSets) throw new NotBuiltFunction(`The Arcade function ${fn} is not built in Studio's form engine here: ${NO_NETWORK}.`, interpreter.line);
      return interpreter.featureSets;
    };

    builtin("FeatureSetByName", (interpreter, args) => {
      arity("FeatureSetByName", args, 2, 4);
      const source = needsSource(interpreter, "FeatureSetByName");
      return new ArcLazyFeatureSet({ kind: args[0].kind || "map", title: toText(args[1]), fields: fieldList(args[2]), geometry: args.length > 3 ? args[3] === true : true },
        source, interpreter.zone);
    }, args => args[0] instanceof ArcFeatureSetCollection);

    builtin("FeatureSetById", (interpreter, args) => {
      arity("FeatureSetById", args, 2, 4);
      const source = needsSource(interpreter, "FeatureSetById");
      return new ArcLazyFeatureSet({ kind: args[0].kind || "map", id: toText(args[1]), fields: fieldList(args[2]), geometry: args.length > 3 ? args[3] === true : true },
        source, interpreter.zone);
    }, args => args[0] instanceof ArcFeatureSetCollection);

    builtin("FeatureSetByRelationshipName", (interpreter, args) => {
      arity("FeatureSetByRelationshipName", args, 2, 4);
      const source = needsSource(interpreter, "FeatureSetByRelationshipName");
      const feature = args[0];
      const oidField = feature.schema && feature.schema.objectIdField;
      const objectId = oidField ? feature.attributes.get(oidField) : null;
      const fields = fieldList(args[2]);
      // A feature not saved yet has no related records (INFERRED): an empty FeatureSet rather than a request.
      if (objectId === null || objectId === undefined) return new ArcFeatureSet([], [], null, false);
      return new ArcLazyFeatureSet({ kind: "related", name: toText(args[1]), objectId: toNumber(objectId), fields, geometry: args.length > 3 ? args[3] === true : true },
        source, interpreter.zone);
    }, args => args[0] instanceof ArcFeature);

    // ---- a FeatureSet against a geometry: the features that meet it (FeatureSet functions Intersects, Contains, Within)

    const { GEOMETRY_RELATIONS } = A;
    if (GEOMETRY_RELATIONS) {
      const narrowed = (fs, keep) => new ArcFeatureSet(fs.fields, fs.features.filter(keep), fs.geometryType, fs.truncated);
      // Intersects(features, geometry), and the order Field Maps' own example writes, Intersects($feature, features).
      builtin("Intersects", (_, args) => {
        arity("Intersects", args, 2);
        const [fs, g] = isFS(args[0]) ? [args[0], args[1]] : [args[1], args[0]];
        return narrowed(fs, f => GEOMETRY_RELATIONS.intersects(f, g));
      }, args => isFS(args[0]) || isFS(args[1]));
      // Contains(containerGeometry, insideFeatures): the features inside the geometry.
      builtin("Contains", (_, args) => { arity("Contains", args, 2); return narrowed(args[1], f => GEOMETRY_RELATIONS.contains(args[0], f)); },
        args => isFS(args[1]) && !isFS(args[0]));
      // Within(innerGeometry, outerFeatures): the features that hold the geometry.
      builtin("Within", (_, args) => { arity("Within", args, 2); return narrowed(args[1], f => GEOMETRY_RELATIONS.contains(f, args[0])); },
        args => isFS(args[1]) && !isFS(args[0]));
    }

    /** One key a form's request is fetched and kept under: the same layer and fields are fetched once. */
    function formRequestKey(r) {
      return JSON.stringify([r.kind, r.title ?? null, r.id ?? null, r.name ?? null, r.objectId ?? null,
        [...(r.fields || ["*"])].map(f => String(f).toLowerCase()).sort(), r.geometry !== false]);
    }

    /**
     * The form and pop-up profiles' `$map`, `$datastore` and `$layer` for a caller that lends FeatureSets (form-info.js,
     * popup-arcade.js). A `$datastore` request is `{kind: "datastore", title | id}`: the caller reads the layer of that
     * name or id in the service of the feature's own layer.
     */
    function formProfile(source, zone) {
      return { $map: new ArcFeatureSetCollection("map"), $datastore: new ArcFeatureSetCollection("datastore"),
        $layer: new ArcLazyFeatureSet({ kind: "layer", fields: ["*"], geometry: true }, source, zone) };
    }

    A.ArcFeatureSetCollection = ArcFeatureSetCollection;
    api.formProfile = formProfile;
    api.formRequestKey = formRequestKey;
    api.ArcFeatureSetCollection = ArcFeatureSetCollection;

    A.ArcFeatureSet = ArcFeatureSet;
    A.ArcPortal = ArcPortal;
    api.ArcFeatureSet = ArcFeatureSet;
    api.ArcPortal = ArcPortal;
  }

  // ------------------------------------------------------------------------------------------------ running one

  /**
   * Runs a data expression and answers `{fields, rows, truncated}` — plain rows, dates as epoch milliseconds. `fetch`
   * is `async request => ({fields, features, geometryType, truncated})`, the caller's, made with the viewer's rights;
   * each layer is asked once per run. The script is run again after each fetch until it needs nothing new.
   */
  async function runDataExpression(Arcade, script, fetch, options = {}) {
    const fetched = new Map();
    const keyOf = r => JSON.stringify([r.portal, r.itemId, r.layerId, [...r.fields].map(f => f.toLowerCase()).sort(), r.geometry,
      r.where || null, r.statistics || null, !!r.countOnly]);
    const lookup = r => fetched.get(keyOf(r)) || null;
    // D-536: the caller answers a request's `where`, `statistics` and `countOnly` with the layer's own queries.
    lookup.pushDown = options.pushDown === true;
    for (let round = 0; round < 12; round++) {
      let value;
      let features;
      try {
        value = Arcade.run(script, options.profile || {}, { featureSets: lookup, zone: options.zone }).value;
        // A pushed-down FeatureSet returned as it is reads its layer only now; what it still needs is fetched like the
        // rest, rather than escaping as an error (D-536: `return Filter(fs, …)` threw FeatureSetNeeded here).
        if (value instanceof api.ArcFeatureSet) features = value.features;
      } catch (e) {
        if (e instanceof FeatureSetNeeded || (e && e.name === "FeatureSetNeeded" && e.request)) {
          fetched.set(keyOf(e.request), await fetch(e.request));
          continue;
        }
        throw e;
      }
      if (!(value instanceof api.ArcFeatureSet)) {
        throw new Error(`A data expression returns a FeatureSet; this one returned a ${Arcade.typeOf(value)}.`);
      }
      const rows = features.map(f => Object.fromEntries(f.attributes.items().map(([k, v]) => [k, v instanceof Arcade.ArcDate ? v.ms : v])));
      return { fields: value.fields, rows, truncated: value.truncated || [...fetched.values()].some(g => g && g.truncated) };
    }
    throw new Error("This data expression asked for more layers than one run reads.");
  }

  const api = { RECORD_CAP, FeatureSetNeeded, sqlParse, sqlValue, sqlTest, install, runDataExpression };

  const Arcade = root.GraticulaArcade || (typeof require === "function" ? (() => { try { return require("./arcade.js"); } catch { return null; } })() : null);
  if (Arcade && typeof Arcade.extend === "function") Arcade.extend(install);

  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaArcadeFeatureSets = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
