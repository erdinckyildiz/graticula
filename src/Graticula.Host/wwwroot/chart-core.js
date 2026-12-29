/*
  A map layer's charts — ADR-367. The logic of Map Viewer's Charts tool: what a chart is, what it asks the layer, what
  the answers mean, and how the chart is drawn. No page state and no fetch, so tests/studio-js runs it headless;
  webmap-charts.js is the page's half.

  A chart is the web map specification's `chart`, an entry of the operational layer's `charts`
  (developers.arcgis.com/web-map-specification/objects/chart/), whose fields are the ArcGIS Charts specification's
  (developers.arcgis.com/javascript/latest/references/charts-components/spec/web-chart/). An edit changes the members
  this file knows and keeps every other as it came.
*/
(function (root) {
  "use strict";

  const isObject = v => v !== null && typeof v === "object" && !Array.isArray(v);
  const list = v => (Array.isArray(v) ? v : []);
  const copy = v => (v === undefined ? undefined : JSON.parse(JSON.stringify(v)));
  const esc = v => String(v ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" }[c]));

  /** The kinds the tool makes, by the specification's series type. */
  const SERIES_KIND = {
    barSeries: "bar", lineSeries: "line", comboLineAndBarSeries: "combo", pieSeries: "pie", histogramSeries: "histogram",
    scatterSeries: "scatter", boxPlotSeries: "box", gaugeSeries: "gauge", heatSeries: "heat", radarSeries: "radar",
  };
  const KIND_SERIES = { bar: "barSeries", line: "lineSeries", pie: "pieSeries", histogram: "histogramSeries",
    scatter: "scatterSeries", box: "boxPlotSeries", gauge: "gaugeSeries", heat: "heatSeries", radar: "radarSeries" };
  const KINDS = ["bar", "line", "pie", "histogram", "scatter", "box", "gauge", "heat", "radar"];
  const STATS = ["count", "sum", "avg", "min", "max"];
  const UNITS = ["hours", "days", "weeks", "months", "quarters", "years"];
  const NUMBERS = new Set(["esriFieldTypeSmallInteger", "esriFieldTypeInteger", "esriFieldTypeBigInteger", "esriFieldTypeDouble", "esriFieldTypeSingle"]);
  const DATES = new Set(["esriFieldTypeDate", "esriFieldTypeDateOnly", "esriFieldTypeTimestampOffset"]);
  const TEXTS = new Set(["esriFieldTypeString"]);
  const VERSION = "24.4.0";
  /** Categories a chart draws: past this the axis is unreadable and the rest is said. */
  const MOST_CATEGORIES = 200;
  const MOST_SERIES = 12;

  const fieldOf = (fields, name) => list(fields).find(f => f && String(f.name).toLowerCase() === String(name || "").toLowerCase()) || null;
  const isDate = f => !!f && DATES.has(f.type);
  const coded = f => !!(f && f.domain && f.domain.type === "codedValue");
  const isNumber = f => !!f && NUMBERS.has(f.type) && !coded(f);
  const numberFields = fields => list(fields).filter(isNumber);
  /** The fields a category axis takes: text, dates and numbers. An identifier is a category of one feature each. */
  const categoryFields = fields => list(fields).filter(f => f && (TEXTS.has(f.type) || DATES.has(f.type) || NUMBERS.has(f.type)));

  // ------------------------------------------------------------------------------------------------- the chart object

  const textOf = t => (isObject(t) && t.visible !== false && isObject(t.content) ? String(t.content.text || "") : "");

  /** What kind a chart is, or null where its series is one this file does not know. */
  function kindOf(chart) {
    const series = list(chart && chart.series).filter(isObject);
    if (!series.length) return null;
    const kinds = new Set(series.map(s => SERIES_KIND[s.type]).filter(Boolean));
    if (kinds.has("box")) return "box";                         // its mean lines are lineSeries beside it
    if (kinds.has("bar") && kinds.has("line")) return "combo";
    return SERIES_KIND[series[0].type] || null;
  }

  const outName = (stat, field) => `${String(stat).toUpperCase()}_${field}`;

  /** The field and the value a split series' `where` names, as this file and Map Viewer write it, or null. */
  function splitOf(where) {
    const m = /^\s*"?([A-Za-z_]\w*)"?\s*=\s*('(?:[^']|'')*'|-?[\d.]+)\s*$/.exec(String(where || ""));
    if (m) return { field: m[1], value: m[2][0] === "'" ? m[2].slice(1, -1).replace(/''/g, "'") : Number(m[2]) };
    const n = /^\s*"?([A-Za-z_]\w*)"?\s+is\s+null\s*$/i.exec(String(where || ""));
    return n ? { field: n[1], value: null } : null;
  }

  /** The editor's choices, read back from a chart. */
  function choiceOf(chart) {
    const c = isObject(chart) ? chart : {};
    const kind = kindOf(c);
    const series = list(c.series).filter(isObject);
    const first = series[0] || {};
    const query = isObject(first.query) ? first.query : {};
    const statOf = s => { const all = list(isObject(s.query) ? s.query.outStatistics : []); return all.find(o => o.outStatisticFieldName === s.y) || all[0] || null; };
    const splits = series.map(s => splitOf(isObject(s.query) ? s.query.where : "")).filter(Boolean);
    const split = kind !== "box" && series.length && splits.length === series.length ? splits[0].field : "";
    const order = isObject(c.orderOptions) && isObject(c.orderOptions.data) ? c.orderOptions.data : {};
    const binning = isObject(first.temporalBinning) ? first.temporalBinning : {};
    const overlays = isObject(first.overlays) ? first.overlays : {};
    const shown = o => isObject(o) && o.visible !== false;
    const axes = list(c.axes);
    const bounds = isObject(axes[kind === "gauge" ? 0 : 1]) ? axes[kind === "gauge" ? 0 : 1] : {};
    const measured = s => { const o = statOf(s); return o ? (String(o.statisticType).toLowerCase() === "count" ? "" : o.onStatisticField) : s.y; };
    const ys = kind === "box" ? list(Array.isArray(first.y) ? first.y : [first.y]) : kind === "histogram" ? [] : kind === "scatter" ? [first.y]
      : kind === "heat" && !statOf(first) ? [] : split ? [measured(first)] : series.map(measured);
    const plain = kind === "histogram" || kind === "scatter" || kind === "box" || !kind;
    return {
      kind,
      x: kind === "gauge" ? "" : String(kind === "box" && ys.includes(first.x) ? "" : first.x || list(query.groupByFieldsForStatistics)[0] || ""),
      stat: plain ? "" : statOf(first) ? String(statOf(first).statisticType).toLowerCase() : kind === "heat" ? "count" : "no_aggregation",
      y: [...new Set(ys.filter(Boolean).map(String))],
      second: kind === "heat" ? String(list(query.groupByFieldsForStatistics)[1] || first.y || "") : "",
      split,
      unit: UNITS.includes(binning.unit) ? binning.unit : "", size: Math.max(1, Math.round(Number(binning.size)) || 1),
      bins: Number(first.binCount) > 0 ? Math.min(256, Math.round(Number(first.binCount))) : 32,
      transform: ["logarithmic", "squareRoot"].includes(first.dataTransformationType) ? first.dataTransformationType : "none",
      stacked: ["stacked", "stacked100"].includes(c.stackedType) ? c.stackedType : "sideBySide",
      rotated: c.rotated === true, area: first.showArea === true, smooth: !!first.lineSmoothed,
      donut: kind === "pie" ? (Number.isFinite(first.innerRadius) ? first.innerRadius : 50) : 0,
      group: Number(isObject(first.sliceGrouping) && first.sliceGrouping.percentageThreshold) || 0,
      trend: shown(overlays.trendLine), mean: shown(overlays.mean), median: shown(overlays.median), dev: shown(overlays.standardDeviation),
      normal: shown(overlays.comparisonDistribution),
      outliers: c.showOutliers === true,
      sort: `${order.orderType === "arcgis-charts-y-value" ? "value" : "category"}-${order.orderBy === "DESC" ? "desc" : "asc"}`,
      title: textOf(c.title), subtitle: textOf(c.subtitle), footer: textOf(c.footer),
      xTitle: kind === "gauge" ? "" : textOf(isObject(axes[0]) ? axes[0].title : null), yTitle: textOf(isObject(axes[1]) ? axes[1].title : null),
      min: Number.isFinite(bounds.minimum) ? bounds.minimum : null, max: Number.isFinite(bounds.maximum) ? bounds.maximum : null,
      log: isObject(axes[1]) && axes[1].isLogarithmic === true,
      legend: !(isObject(c.legend) && c.legend.visible === false),
      labels: series.some(s => isObject(s.dataLabels) && s.dataLabels.visible !== false),
    };
  }

  /**
   * A chart written from the editor's choices over the one it was, or a new one. `values` are the split field's, one
   * series each. What the choices do not name — symbols, formats, guides, another client's members — is kept.
   */
  function apply(chart, choice, { fields = [], objectIdField = "OBJECTID", values = [], id = null, names = {}, countName = "Count", noValue = "No value" } = {}) {
    const was = isObject(chart) ? copy(chart) : {};
    const sameKind = choice.kind === kindOf(was);
    const kind = choice.kind;
    const before = list(was.series).filter(isObject);
    const type = KIND_SERIES[kind];
    const kept = i => (sameKind && before[i] && (before[i].type === type || kind === "combo") ? before[i] : {});
    const alias = name => { const f = fieldOf(fields, name); return (f && f.alias) || name || ""; };
    const stat = choice.stat && choice.stat !== "no_aggregation" ? choice.stat : null;
    const on = y => (stat === "count" ? objectIdField : y);
    const aggregated = y => (stat ? { outStatistics: [{ statisticType: stat, onStatisticField: on(y), outStatisticFieldName: outName(stat, on(y)) }] } : {});
    const yName = y => (stat ? outName(stat, on(y)) : y);
    const ys = stat === "count" || !choice.y.length ? [choice.y[0] || ""] : choice.y;
    const measure = stat === "count" ? countName : alias(ys[0]);
    const base = i => ({ ...kept(i), type: type || kept(i).type || "barSeries", id: kept(i).id || `s${i}` });
    const overlaid = (s, wanted) => {
      s.overlays = { ...(isObject(s.overlays) ? s.overlays : {}), type: "chartOverlays" };
      for (const [k, yes] of wanted) {
        if (isObject(s.overlays[k])) s.overlays[k].visible = !!yes;
        else if (yes) s.overlays[k] = { type: "chartOverlay", created: true, visible: true };
      }
      return s;
    };
    let series;

    if (kind === "histogram") {
      series = [overlaid({ ...base(0), name: alias(choice.x), x: choice.x, binCount: choice.bins, dataTransformationType: choice.transform || "none" },
        [["mean", choice.mean], ["median", choice.median], ["standardDeviation", choice.dev], ["comparisonDistribution", choice.normal]])];
    } else if (kind === "scatter") {
      series = [overlaid({ ...base(0), name: alias(choice.y[0]), x: choice.x, y: choice.y[0] || "" }, [["trendLine", choice.trend]])];
    } else if (kind === "box") {
      series = [{ ...base(0), name: choice.y.map(alias).join(", "), x: choice.x || choice.y[0] || "", y: choice.y.length === 1 ? choice.y[0] : choice.y.slice() }, ...before.slice(sameKind ? 1 : before.length)];
    } else if (kind === "gauge") {
      series = [{ ...base(0), name: measure, x: yName(ys[0]), y: yName(ys[0]), query: { ...(kept(0).query || {}), ...aggregated(ys[0]) } }];
    } else if (kind === "heat") {
      series = [{ ...base(0), name: measure, x: choice.x, y: choice.second, query: { ...(kept(0).query || {}), groupByFieldsForStatistics: [choice.x, choice.second], ...aggregated(ys[0]) } }];
      if (choice.unit) series[0].temporalBinning = { ...(isObject(series[0].temporalBinning) ? series[0].temporalBinning : {}), unit: choice.unit, size: Math.max(1, choice.size || 1) };
      else delete series[0].temporalBinning;
    } else {
      const each = choice.split
        ? values.slice(0, MOST_SERIES).map(v => ({ y: ys[0], where: equals(choice.split, v, fieldOf(fields, choice.split)), name: v === null ? noValue : String(names[v] ?? v) }))
        : ys.map(y => ({ y, name: stat === "count" ? countName : alias(y) }));
      series = (each.length ? each : [{ y: ys[0], name: measure }]).map((e, i) => {
        const s = base(i);
        const q = { ...(isObject(s.query) ? s.query : {}), ...aggregated(e.y) };
        if (stat) q.groupByFieldsForStatistics = [choice.x];
        else { delete q.groupByFieldsForStatistics; delete q.outStatistics; q.outFields = [...new Set([choice.x, e.y])]; }
        if (e.where) q.where = e.where; else if (splitOf(q.where)) delete q.where;
        Object.assign(s, { name: e.name, x: choice.x, y: yName(e.y), query: q });
        if (s.type === "lineSeries") {
          s.showArea = !!choice.area;
          if (choice.smooth) s.lineSmoothed = s.lineSmoothed || true; else delete s.lineSmoothed;
        }
        if (kind === "pie") {
          s.innerRadius = choice.donut;
          if (choice.group > 0) s.sliceGrouping = { ...(isObject(s.sliceGrouping) ? s.sliceGrouping : {}), percentageThreshold: choice.group };
          else delete s.sliceGrouping;
        }
        if (["line", "bar", "combo", "pie"].includes(kind) && isDate(fieldOf(fields, choice.x))) {
          s.binTemporalData = !!choice.unit;
          if (choice.unit) s.temporalBinning = { ...(isObject(s.temporalBinning) ? s.temporalBinning : {}), unit: choice.unit, size: Math.max(1, choice.size || 1) };
          else delete s.temporalBinning;
        } else { delete s.binTemporalData; delete s.temporalBinning; }
        return s;
      });
    }
    if (!["histogram", "scatter", "box", "heat"].includes(kind)) {
      for (const s of series) {
        if (isObject(s.dataLabels)) s.dataLabels.visible = !!choice.labels;
        else if (choice.labels) s.dataLabels = { type: "chartText", visible: true, content: { type: "esriTS" } };
      }
    }

    const out = { ...was, version: was.version || VERSION, type: "chart", id: was.id || id || "chart", series };
    const say = (key, words) => {
      const held = isObject(out[key]) ? out[key] : {};
      if (words) out[key] = { ...held, type: "chartText", visible: true, content: { type: "esriTS", ...(isObject(held.content) ? held.content : {}), text: words } };
      else if (isObject(out[key])) out[key] = { ...held, visible: false };
    };
    say("title", choice.title); say("subtitle", choice.subtitle); say("footer", choice.footer);

    if (kind !== "pie") {
      const axis = (i, words) => {
        const a = { labels: { type: "chartText", visible: true, content: { type: "esriTS" } }, ...(sameKind && isObject(list(was.axes)[i]) ? list(was.axes)[i] : {}), type: "chartAxis" };
        const t = isObject(a.title) ? a.title : {};
        a.title = { ...t, type: "chartText", visible: !!words, content: { type: "esriTS", ...(isObject(t.content) ? t.content : {}), text: words || "" } };
        return a;
      };
      const axes = kind === "gauge" ? [axis(0, "")] : [axis(0, choice.xTitle), axis(1, choice.yTitle)];
      const value = axes[axes.length - 1];
      value.minimum = Number.isFinite(choice.min) ? choice.min : null;
      value.maximum = Number.isFinite(choice.max) ? choice.max : null;
      if (kind !== "gauge" && (choice.log || value.isLogarithmic)) value.isLogarithmic = !!choice.log;
      out.axes = [...axes, ...(sameKind ? list(was.axes).slice(axes.length) : [])];
    } else delete out.axes;

    if (["bar", "line", "combo"].includes(kind)) out.stackedType = choice.stacked; else delete out.stackedType;
    out.rotated = (kind === "bar" || kind === "box") && !!choice.rotated;
    if (kind === "box") out.showOutliers = !!choice.outliers; else delete out.showOutliers;
    if (["bar", "pie", "line", "radar", "combo"].includes(kind)) {
      const [by, way] = String(choice.sort || "category-asc").split("-");
      out.orderOptions = { ...(isObject(out.orderOptions) ? out.orderOptions : {}),
        data: { orderType: by === "value" ? "arcgis-charts-y-value" : "arcgis-charts-category", orderBy: way === "desc" ? "DESC" : "ASC" } };
    } else if (isObject(out.orderOptions)) delete out.orderOptions.data;
    out.legend = { ...(isObject(out.legend) ? out.legend : {}), type: "chartLegend", visible: !!choice.legend };
    return out;
  }

  /** The first sensible chart of a kind for a layer: its first text field counted, or its first number spread. */
  function first(kind, fields, displayField) {
    const cats = categoryFields(fields);
    const nums = numberFields(fields);
    const texts = cats.filter(f => TEXTS.has(f.type) || coded(f));
    const date = cats.find(isDate);
    const x = (texts.find(f => f.name !== displayField) || texts[0] || cats[0] || {}).name || "";
    const n = i => (nums[i] || nums[0] || {}).name || "";
    const base = { kind, x, stat: "count", y: [], second: "", split: "", unit: "", size: 1, bins: 32, transform: "none", stacked: "sideBySide", rotated: false,
      area: false, smooth: false, donut: 0, group: 0, trend: kind === "scatter", mean: kind === "histogram", median: false, dev: false, normal: false, outliers: false,
      sort: kind === "bar" || kind === "pie" ? "value-desc" : "category-asc", title: "", subtitle: "", footer: "", xTitle: "", yTitle: "", min: null, max: null, log: false,
      legend: true, labels: kind === "pie" || kind === "gauge" };
    if (kind === "line" && date) return { ...base, x: date.name, unit: "months" };
    if (kind === "histogram") return { ...base, x: n(0), stat: "" };
    if (kind === "scatter") return { ...base, x: n(0), y: nums.slice(1, 2).map(f => f.name), stat: "" };
    if (kind === "box") return { ...base, x: "", y: [n(0)].filter(Boolean), stat: "" };
    if (kind === "gauge") return { ...base, x: "" };
    if (kind === "heat") return { ...base, second: (texts.find(f => f.name !== x) || {}).name || "" };
    return base;
  }

  /** What still has to be chosen before the chart can be drawn, as a word of the editor's, or null. */
  function missing(choice, fields) {
    const has = name => !!fieldOf(fields, name);
    if (choice.kind === "gauge") return choice.stat !== "count" && !has(choice.y[0]) ? "number" : null;
    if (choice.kind === "box") return choice.y.some(has) ? null : "number";
    if (choice.kind === "histogram") return has(choice.x) ? null : "number";
    if (!has(choice.x)) return "category";
    if (choice.kind === "scatter") return has(choice.y[0]) ? null : "number";
    if (choice.kind === "heat" && !has(choice.second)) return "second";
    if (choice.stat !== "count" && !choice.y.some(has)) return "number";
    return null;
  }

  // ------------------------------------------------------------------------------------------------- asking the layer

  const pad = (n, w = 2) => String(n).padStart(w, "0");
  const quote = v => `'${String(v).replace(/'/g, "''")}'`;

  /** A value of a field as SQL writes it. */
  function literal(value, field) {
    if (field && field.type === "esriFieldTypeDateOnly") return `DATE ${quote(typeof value === "number" ? new Date(value).toISOString().slice(0, 10) : value)}`;
    if (isDate(field)) {
      const d = new Date(typeof value === "number" ? value : Date.parse(value));
      return `TIMESTAMP '${pad(d.getUTCFullYear(), 4)}-${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())} ${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())}:${pad(d.getUTCSeconds())}${d.getUTCMilliseconds() ? "." + pad(d.getUTCMilliseconds(), 3) : ""}'`;
    }
    return field && NUMBERS.has(field.type) && Number.isFinite(Number(value)) ? String(Number(value)) : quote(value);
  }
  const equals = (name, value, field) => (value === null || value === undefined ? `${name} IS NULL` : `${name} = ${literal(value, field)}`);
  /** The features of a mark: a moment is answered in whole milliseconds and may be kept finer, so it is asked for as the millisecond it is in. */
  const holding = (name, value, field) => (typeof value === "number" && field && field.type === "esriFieldTypeDate" ? `${name} >= ${literal(value, field)} AND ${name} < ${literal(value + 1, field)}` : equals(name, value, field));
  const and = (...parts) => {
    const said = parts.map(p => String(p || "").trim()).filter(p => p && p !== "1=1");
    return said.length ? said.map(p => (said.length > 1 ? `(${p})` : p)).join(" AND ") : "1=1";
  };

  /**
   * Reads a chart's data. `ask(params)` answers the layer's query document; `where` is the map's filter on the layer.
   * Every number is the database's own: counts, sums and quartiles are asked for, not worked out from a sample. Two are
   * drawn from rows — a scatterplot's points and an unaggregated chart's — and those say when the layer holds more.
   */
  async function read(chart, { ask, where = "1=1", info = {}, named = (n, v) => v, points = 10000 }) {
    const fields = list(info.fields);
    const choice = choiceOf(chart);
    const kind = choice.kind;
    if (!kind) return { kind: null };
    const need = missing(choice, fields);
    if (need) return { kind, need };
    const oid = info.objectIdField || (fields.find(f => f.type === "esriFieldTypeOID") || {}).name || "OBJECTID";
    const base = and(where, isObject(chart.dataFilters) ? chart.dataFilters.where : "");
    const xField = fieldOf(fields, choice.x);
    const page = Math.max(1, Number(info.maxRecordCount) || 2000);

    /** Every row of a grouped or a plain query, in pages, up to `most`; `more` says it stopped there. */
    const rows = async (params, most) => {
      const out = [];
      for (let offset = 0; ; offset += page) {
        const got = await ask({ ...params, returnGeometry: false, resultOffset: offset, resultRecordCount: page });
        const batch = list(got && got.features).map(f => f.attributes || {});
        out.push(...batch);
        if (out.length > most) return { rows: out.slice(0, most), more: true };
        if (batch.length < page && !(got && got.exceededTransferLimit && batch.length)) return { rows: out, more: false };
        if (batch.length < page) offset += batch.length - page;            // a server that answers short pages
      }
    };
    const one = async (stats, w = base) => { const got = await ask({ where: w, outStatistics: JSON.stringify(stats), returnGeometry: false }); return ((list(got && got.features)[0] || {}).attributes) || {}; };
    const value = (row, name) => { if (name in row) return row[name]; const k = Object.keys(row).find(key => key.toLowerCase() === String(name).toLowerCase()); return k === undefined ? null : row[k]; };
    const st = (type, field, out, at) => ({ statisticType: type, onStatisticField: field, outStatisticFieldName: out, ...(at === undefined ? {} : { statisticParameters: { value: at } }) });

    if (kind === "histogram") {
      const f = choice.x;
      const holds = and(base, `${f} IS NOT NULL`, choice.transform === "logarithmic" ? `${f} > 0` : choice.transform === "squareRoot" ? `${f} >= 0` : "");
      const s = await one([st("count", f, "n"), st("min", f, "lo"), st("max", f, "hi"), st("avg", f, "mean"), st("stddev", f, "dev"), st("percentile_cont", f, "median", 0.5)], holds);
      const n = Number(value(s, "n")) || 0;
      if (!n) return { kind, empty: true };
      const go = { none: v => v, logarithmic: Math.log, squareRoot: Math.sqrt }[choice.transform];
      const back = { none: v => v, logarithmic: Math.exp, squareRoot: v => v * v }[choice.transform];
      const lo = Number(value(s, "lo")), hi = Number(value(s, "hi"));
      const count = lo === hi ? 1 : choice.bins;
      const step = (go(hi) - go(lo)) / count;
      const edges = Array.from({ length: count + 1 }, (_, i) => (i === 0 ? lo : i === count ? hi : back(go(lo) + step * i)));
      const wheres = edges.slice(0, -1).map((e, i) => `${f} >= ${e} AND ${f} ${i === count - 1 ? "<=" : "<"} ${edges[i + 1]}`);
      const bins = new Array(count).fill(0);
      // Each value once with its count where they are few; a column of a million different values is counted bin by bin
      // instead. Both are exact.
      const grouped = n > 20000 ? null : await rows({ where: holds, groupByFieldsForStatistics: f, outStatistics: JSON.stringify([st("count", f, "c")]), orderByFields: f }, 20000);
      if (grouped) {
        for (const r of grouped.rows) {
          const v = Number(value(r, f));
          let i = count - 1;
          while (i > 0 && v < edges[i]) i--;
          bins[i] += Number(value(r, "c")) || 0;
        }
      } else {
        for (let i = 0; i < count; i += 6) {
          const got = await Promise.all(wheres.slice(i, i + 6).map(w => ask({ where: and(holds, w), returnCountOnly: true })));
          got.forEach((g, j) => { bins[i + j] = Number(g && g.count) || 0; });
        }
      }
      return { kind, n, edges, bins, wheres, mean: Number(value(s, "mean")), median: Number(value(s, "median")), dev: Number(value(s, "dev")) || 0, transform: choice.transform, lo, hi };
    }

    if (kind === "scatter") {
      const [x, y] = [choice.x, choice.y[0]];
      const holds = and(base, `${x} IS NOT NULL`, `${y} IS NOT NULL`);
      const [got, counted] = await Promise.all([rows({ where: holds, outFields: [...new Set([oid, x, y])].join(","), orderByFields: oid }, points), ask({ where: holds, returnCountOnly: true })]);
      const pts = got.rows.map(r => ({ id: value(r, oid), x: Number(value(r, x)), y: Number(value(r, y)) })).filter(p => Number.isFinite(p.x) && Number.isFinite(p.y));
      return pts.length ? { kind, points: pts, total: Number(counted && counted.count) || pts.length, fit: fitLine(pts), oid } : { kind, empty: true };
    }

    if (kind === "box") {
      const by = xField ? choice.x : null;
      const ys = choice.y.filter(y => fieldOf(fields, y));
      const boxes = [];
      let more = false;
      for (const y of ys) {
        const f = fieldOf(fields, y);
        const holds = and(base, `${y} IS NOT NULL`);
        const got = await rows({ where: holds, outStatistics: JSON.stringify([st("count", y, "n"), st("min", y, "lo"), st("max", y, "hi"), st("avg", y, "mean"),
          st("percentile_cont", y, "q1", 0.25), st("percentile_cont", y, "q2", 0.5), st("percentile_cont", y, "q3", 0.75)]),
          ...(by ? { groupByFieldsForStatistics: by, orderByFields: by } : {}) }, 60);
        more = more || got.more;
        for (const r of got.rows) {
          if (!Number(value(r, "n"))) continue;
          const cat = by ? value(r, by) : null;
          const b = { label: by ? labelOf(cat, xField, named) : (f.alias || f.name), series: ys.length > 1 && by ? (f.alias || f.name) : "", y, where: by ? holding(by, cat, xField) : `${y} IS NOT NULL` };
          for (const k of ["n", "lo", "hi", "mean", "q1", "q2", "q3"]) b[k] = Number(value(r, k));
          const reach = 1.5 * (b.q3 - b.q1);
          b.from = b.lo; b.to = b.hi; b.far = [];
          // Without outliers a whisker reaches the farthest value; with them, the farthest within 1.5 box lengths (Tukey).
          if (choice.outliers && (b.lo < b.q1 - reach || b.hi > b.q3 + reach)) {
            const mine = and(holds, by ? b.where : "");
            const inside = await one([st("min", y, "lo"), st("max", y, "hi")], and(mine, `${y} >= ${b.q1 - reach}`, `${y} <= ${b.q3 + reach}`));
            b.from = Number(value(inside, "lo")); b.to = Number(value(inside, "hi"));
            const far = await rows({ where: and(mine, `${y} < ${b.q1 - reach} OR ${y} > ${b.q3 + reach}`), outFields: [...new Set([oid, y])].join(","), orderByFields: oid }, 500);
            b.far = far.rows.map(o => Number(value(o, y)));
          }
          boxes.push(b);
        }
      }
      return boxes.length ? { kind, boxes, more } : { kind, empty: true };
    }

    const stat = choice.stat !== "no_aggregation" ? choice.stat : null;
    const measured = choice.stat === "count" ? oid : choice.y[0];
    if (kind === "gauge") {
      const s = list(chart.series)[0];
      const w = and(base, isObject(s.query) ? s.query.where : "");
      const got = stat ? await one([st(stat, measured, "v"), ...(stat === "count" ? [] : [st("max", measured, "top"), st("min", measured, "low")])], w)
        : { v: value((await rows({ where: w, outFields: measured, orderByFields: oid, }, 1)).rows[0] || {}, measured) };
      const v = value(got, "v");
      return v === null || v === undefined ? { kind, empty: true } : { kind, value: Number(v), low: Number(value(got, "low")), top: Number(value(got, "top")) };
    }

    if (kind === "heat") {
      const second = fieldOf(fields, choice.second);
      // A date is cut into periods here, as a bar chart's is, from each moment's own count, sum, least and greatest.
      const cutX = !!choice.unit && isDate(xField), cutY = !!choice.unit && isDate(second);
      if (cutX || cutY) {
        const read = await rows({ where: base, groupByFieldsForStatistics: `${choice.x},${choice.second}`, orderByFields: `${choice.x},${choice.second}`,
          outStatistics: JSON.stringify([st("count", measured, "gn"), ...((stat || "count") === "count" ? [] : [st("sum", measured, "gs"), st("min", measured, "gl"), st("max", measured, "gh")])]) }, 50000);
        if (!read.rows.length) return { kind, empty: true };
        const at = (v, cut) => (cut && v !== null && v !== undefined ? periodStart(typeof v === "number" ? v : Date.parse(v), choice.unit, choice.size) : v ?? null);
        const held = new Map();
        for (const r of read.rows) {
          const a = at(value(r, choice.x), cutX), b = at(value(r, choice.second), cutY), key = JSON.stringify([a, b]);
          const h = held.get(key) || { a, b, n: 0, s: 0, l: Infinity, h: -Infinity };
          h.n += Number(value(r, "gn")) || 0; h.s += Number(value(r, "gs")) || 0;
          if (num(value(r, "gl")) !== null) { h.l = Math.min(h.l, Number(value(r, "gl"))); h.h = Math.max(h.h, Number(value(r, "gh"))); }
          held.set(key, h);
        }
        const all = [...held.values()];
        const axis = (key, cut, field) => {
          const seen = [...new Set(all.map(h => h[key]))].map(v => ({ value: v, label: cut && v !== null ? periodLabel(v, choice.unit) : labelOf(v, field, named) }));
          return seen.sort((p, q) => compare(p.value, q.value, p.label, q.label));
        };
        const holds = (name, v, cut, field) => (cut && v !== null ? `${name} >= ${literal(v, field)} AND ${name} < ${literal(periodNext(v, choice.unit, choice.size), field)}` : holding(name, v, field));
        return { kind, xs: axis("a", cutX, xField), ys: axis("b", cutY, second), more: read.more,
          cells: all.map(h => ({ x: h.a, y: h.b, v: stat === "sum" ? h.s : stat === "avg" ? (h.n ? h.s / h.n : null) : stat === "min" ? (h.n ? h.l : null) : stat === "max" ? (h.n ? h.h : null) : h.n,
            where: and(holds(choice.x, h.a, cutX, xField), holds(choice.second, h.b, cutY, second)) })) };
      }
      const got = await rows({ where: base, groupByFieldsForStatistics: `${choice.x},${choice.second}`, outStatistics: JSON.stringify([st(stat || "count", measured, "v")]), orderByFields: `${choice.x},${choice.second}` }, 5000);
      if (!got.rows.length) return { kind, empty: true };
      const xs = new Map(), ys = new Map(), cells = [];
      for (const r of got.rows) {
        const a = value(r, choice.x), b = value(r, choice.second);
        if (!xs.has(a)) xs.set(a, { value: a, label: labelOf(a, xField, named) });
        if (!ys.has(b)) ys.set(b, { value: b, label: labelOf(b, second, named) });
        cells.push({ x: a, y: b, v: num(value(r, "v")), where: and(holding(choice.x, a, xField), holding(choice.second, b, second)) });
      }
      const inOrder = m => [...m.values()].sort((p, q) => compare(p.value, q.value, p.label, q.label));
      return { kind, xs: inOrder(xs), ys: inOrder(ys), cells, more: got.more };
    }

    // Bar, line, combo, pie and radar: a value for each category, for each series.
    const cats = new Map();
    const series = [];
    let more = false;
    const dated = isDate(xField) && !!choice.unit;
    for (const s of list(chart.series).filter(isObject)) {
      if (s.visible === false || !SERIES_KIND[s.type]) continue;
      const q = isObject(s.query) ? s.query : {};
      const o = list(q.outStatistics).find(z => z.outStatisticFieldName === s.y) || list(q.outStatistics)[0] || null;
      const type = o ? String(o.statisticType).toLowerCase() : null;
      const w = and(base, q.where);
      const index = series.length;
      series.push({ name: String(s.name || ""), kind: SERIES_KIND[s.type], area: s.showArea === true, smooth: !!s.lineSmoothed, colour: colourOf(s.fillSymbol || s.lineSymbol), where: q.where || "" });
      const put = (key, val, raw) => {
        if (!cats.has(key)) cats.set(key, { key, raw, values: [] });
        cats.get(key).values[index] = val;
      };
      if (!o) {
        const got = await rows({ where: w, outFields: [...new Set([oid, choice.x, s.y])].join(","), orderByFields: oid }, 1000);
        more = more || got.more;
        for (const r of got.rows) { const id = value(r, oid); put(`#${id}`, num(value(r, s.y)), value(r, choice.x)); cats.get(`#${id}`).id = id; }
        continue;
      }
      const f = type === "count" && !fieldOf(fields, o.onStatisticField) ? oid : o.onStatisticField;
      // A date cut into periods is put together here from each moment's own count, sum, least and greatest.
      const wanted = dated ? [st("count", f, "gn"), ...(type === "count" ? [] : [st("sum", f, "gs"), st("min", f, "gl"), st("max", f, "gh")])] : [{ ...o, onStatisticField: f, outStatisticFieldName: "gv" }];
      const got = await rows({ where: dated ? and(w, `${choice.x} IS NOT NULL`) : w, groupByFieldsForStatistics: choice.x, outStatistics: JSON.stringify(wanted), orderByFields: choice.x }, dated ? 50000 : 20000);
      more = more || got.more;
      if (!dated) { for (const r of got.rows) { const v = value(r, choice.x); put(v === null ? "\u0000" : String(v), num(value(r, "gv")), v); } continue; }
      const held = new Map();
      for (const r of got.rows) {
        const at = value(r, choice.x);
        const start = periodStart(typeof at === "number" ? at : Date.parse(at), choice.unit, choice.size);
        const h = held.get(start) || { n: 0, s: 0, l: Infinity, h: -Infinity };
        h.n += Number(value(r, "gn")) || 0; h.s += Number(value(r, "gs")) || 0;
        if (num(value(r, "gl")) !== null) { h.l = Math.min(h.l, Number(value(r, "gl"))); h.h = Math.max(h.h, Number(value(r, "gh"))); }
        held.set(start, h);
      }
      for (const [start, h] of held) put(String(start), type === "count" ? h.n : !h.n ? null : type === "sum" ? h.s : type === "avg" ? h.s / h.n : type === "min" ? h.l : h.h, start);
    }
    // What a split leaves out, counted rather than remembered: the values may have come after the series were made.
    let left = 0;
    if (choice.split) {
      const sf = fieldOf(fields, choice.split), held = list(chart.series).map(s => splitOf(s.query && s.query.where)).filter(Boolean).map(s => s.value);
      const named1 = held.filter(v => v !== null).map(v => `NOT (${equals(choice.split, v, sf)})`).join(" AND ");
      const got = await ask({ where: and(base, held.includes(null) ? and(`${choice.split} IS NOT NULL`, named1) : named1 ? `${choice.split} IS NULL OR (${named1})` : ""), returnCountOnly: true });
      left = Number(got && got.count) || 0;
    }
    let categories = [...cats.values()];
    if (!categories.length) return { kind, empty: true };
    if (dated && kind !== "pie" && kind !== "radar") categories = fillPeriods(categories, choice.unit, choice.size, choice.stat === "count" || choice.stat === "sum" ? 0 : null, series.length);
    for (const c of categories) {
      c.label = dated ? periodLabel(Number(c.raw), choice.unit) : labelOf(c.raw, xField, named);
      c.where = c.id !== undefined ? `${oid} = ${Number(c.id)}` : dated ? `${choice.x} >= ${literal(Number(c.raw), xField)} AND ${choice.x} < ${literal(periodNext(Number(c.raw), choice.unit, choice.size), xField)}` : holding(choice.x, c.raw, xField);
      c.total = c.values.reduce((t, v) => t + (Number(v) || 0), 0);
    }
    const [by, way] = choice.sort.split("-");
    const sign = way === "desc" ? -1 : 1;
    // Rows an author typed, in a chart that names no order, stay as typed (a story's, ADR-384).
    if (!info.asGiven || isObject(chart.orderOptions)) categories.sort((p, q) => sign * (by === "value" ? p.total - q.total : compare(p.raw, q.raw, p.label, q.label)));
    const all = categories.length;
    if (kind === "pie") {
      const positive = categories.filter(c => c.values[0] > 0);
      const total = positive.reduce((t, c) => t + c.values[0], 0);
      if (!total) return { kind, empty: true };
      const least = choice.group > 0 ? (total * choice.group) / 100 : 0;
      const keep = new Set(positive.slice().sort((p, q) => q.total - p.total).filter((c, i) => c.values[0] >= least && i < 24));
      const rest = positive.filter(c => !keep.has(c));
      // A single small slice is itself: "Other" holding one category would only hide its name.
      if (rest.length < 2) return { kind, categories: positive, series, total, more, donut: choice.donut };
      const words = String(((list(chart.series)[0] || {}).sliceGrouping || {}).label || "");
      return { kind, series, total, more, donut: choice.donut, categories: [...positive.filter(c => keep.has(c)),
        { other: rest.length, label: words, values: [rest.reduce((t, c) => t + c.values[0], 0)], where: rest.map(c => `(${c.where})`).join(" OR ") }] };
    }
    return { kind, categories: categories.slice(0, kind === "radar" ? 24 : MOST_CATEGORIES), series, all, more, dated, left, split: choice.split };
  }

  const num = v => (v === null || v === undefined || v === "" || !Number.isFinite(Number(v)) ? null : Number(v));
  const compare = (a, b, la, lb) => {
    const none = v => v === null || v === undefined;
    if (none(a) || none(b)) return Number(none(a)) - Number(none(b));
    return typeof a === "number" && typeof b === "number" ? a - b : String(la).localeCompare(String(lb), undefined, { numeric: true });
  };

  /** A category's name, or null for a missing value: the page says "No value" in its language. */
  function labelOf(value, field, named) {
    if (value === null || value === undefined || value === "") return null;
    if (isDate(field)) {
      const d = new Date(value);
      if (!Number.isFinite(d.getTime())) return String(value);
      return d.getTime() % 86400000 === 0 ? d.toISOString().slice(0, 10) : d.toISOString().slice(0, 16).replace("T", " ");
    }
    return String(field ? named(field.name, value) : value);
  }

  /** The start of the period a moment falls in, in UTC; weeks start on Monday. */
  function periodStart(ms, unit, size = 1) {
    const d = new Date(ms);
    const y = d.getUTCFullYear();
    if (unit === "years") return Date.UTC(y - (y % size), 0, 1);
    if (unit === "quarters" || unit === "months") {
      const months = y * 12 + d.getUTCMonth();
      const at = months - (months % ((unit === "quarters" ? 3 : 1) * size));
      return Date.UTC(Math.floor(at / 12), at % 12, 1);
    }
    const DAY = 86400000;
    const length = { hours: 3600000, days: DAY, weeks: 7 * DAY }[unit] * size;
    const zero = unit === "weeks" ? -3 * DAY : 0;                                   // 1969-12-29 was a Monday
    return Math.floor((ms - zero) / length) * length + zero;
  }
  function periodNext(start, unit, size = 1) {
    const d = new Date(start);
    if (unit === "years") return Date.UTC(d.getUTCFullYear() + size, 0, 1);
    if (unit === "quarters" || unit === "months") return Date.UTC(d.getUTCFullYear(), d.getUTCMonth() + (unit === "quarters" ? 3 : 1) * size, 1);
    return start + { hours: 3600000, days: 86400000, weeks: 604800000 }[unit] * size;
  }
  function periodLabel(start, unit) {
    const iso = new Date(start).toISOString();
    if (unit === "years") return iso.slice(0, 4);
    if (unit === "quarters") return `${iso.slice(0, 4)} Q${Math.floor(new Date(start).getUTCMonth() / 3) + 1}`;
    if (unit === "months") return iso.slice(0, 7);
    return unit === "hours" ? iso.slice(0, 16).replace("T", " ") : iso.slice(0, 10);
  }
  /** The empty periods between the first and the last: a gap in the data is a gap on the axis, not two months side by side. */
  function fillPeriods(categories, unit, size, value, count) {
    const by = new Map(categories.map(c => [Number(c.raw), c]));
    const at = [...by.keys()].sort((a, b) => a - b);
    const out = [];
    for (let t = at[0], i = 0; t <= at[at.length - 1] && i < 5000; t = periodNext(t, unit, size), i++) {
      const c = by.get(t) || { key: String(t), raw: t, values: [] };
      for (let s = 0; s < count; s++) if (c.values[s] === undefined) c.values[s] = value;
      out.push(c);
    }
    return out;
  }

  /** The least-squares line of a set of points and how much of the spread it explains. */
  function fitLine(points) {
    const n = points.length;
    if (n < 2) return null;
    const mx = points.reduce((t, p) => t + p.x, 0) / n, my = points.reduce((t, p) => t + p.y, 0) / n;
    let sxx = 0, sxy = 0, syy = 0;
    for (const p of points) { sxx += (p.x - mx) ** 2; sxy += (p.x - mx) * (p.y - my); syy += (p.y - my) ** 2; }
    if (!sxx) return null;
    const slope = sxy / sxx;
    return { slope, intercept: my - slope * mx, r2: syy ? (sxy * sxy) / (sxx * syy) : 1 };
  }

  /** An Esri symbol's colour as CSS, or null; only numbers are let through. */
  function colourOf(symbol) {
    const c = isObject(symbol) && Array.isArray(symbol.color) ? symbol.color.map(Number) : null;
    if (!c || c.length < 3 || c.slice(0, 3).some(v => !Number.isFinite(v))) return null;
    const a = Number.isFinite(c[3]) ? c[3] : 255;
    return `rgba(${c.slice(0, 3).map(v => Math.max(0, Math.min(255, Math.round(v)))).join(",")},${+(Math.max(0, Math.min(255, a)) / 255).toFixed(3)})`;
  }

  // ------------------------------------------------------------------------------------------------- drawing

  /** Round numbers from below the least to above the greatest. */
  function ticks(lo, hi, want = 5) {
    if (!(hi > lo)) hi = lo + (Math.abs(lo) || 1);
    const raw = (hi - lo) / Math.max(1, want);
    const p = 10 ** Math.floor(Math.log10(raw));
    const step = [1, 2, 2.5, 5, 10].map(m => m * p).find(s => s >= raw * 0.999) || 10 * p;
    const out = [];
    for (let v = Math.floor(lo / step + 1e-9) * step, i = 0; i < 50; v += step, i++) { out.push(+v.toPrecision(12)); if (v >= hi - step * 1e-6) break; }
    return out;
  }

  /** A series' colour: the page's eight, then the same eight lighter, so a ninth is not taken for the first. */
  const colour = i => { const own = `var(--c${(i % 8) + 1})`, part = [0, 74, 50][Math.floor(i / 8) % 3]; return part ? `color-mix(in srgb, ${own} ${part}%, var(--surface))` : own; };
  const f1 = v => (Number.isFinite(v) ? v.toFixed(1) : "0");
  const LETTER = 6.5;                                                               // a 12px letter's usual width
  const cut = (t, room) => (t.length > room ? `${t.slice(0, Math.max(1, room - 1))}…` : t);

  /** The words a chart is said in; the page passes its own language's. */
  const WORDS = { none: "No value", other: "Other", value: "{0}: {1}", series: "{0}, {1}: {2}", percent: "{0}: {1} ({2})", bin: "{0} to {1}: {2}", point: "{0}, {1}",
    box: "{0}: median {1}, quartiles {2} and {3}, from {4} to {5}", cell: "{0}, {1}: {2}", mean: "Mean {0}", median: "Median {0}", dev: "Standard deviation {0}" };

  /**
   * The chart as SVG, W by H pixels. `say` gives the page's words and `number` its numbers. Every mark that can be
   * picked is a `<g class="cmark" data-mark="n">`, and `marks` lists what each one is and which features it stands for.
   */
  function draw(chart, data, W, H, { number = v => String(v), say = {}, axes = {} } = {}) {
    // An axis without a title of its own is called what it shows, as ArcGIS calls it, where there is room to say it.
    const given = choiceOf(chart);
    const choice = { ...given, xTitle: given.xTitle || (H > 170 && axes.x) || "", yTitle: given.yTitle || (W > 300 && axes.y) || "" };
    const words = { ...WORDS, ...say };
    const put = (key, ...v) => String(words[key]).replace(/\{(\d)\}/g, (_, i) => String(v[Number(i)] ?? ""));
    const nameOf = label => (label === null || label === undefined || label === "" ? words.none : String(label));
    const marks = [];
    const mark = (label, where, body, extra = {}) => { marks.push({ label, where, ...extra }); return `<g class="cmark" data-mark="${marks.length - 1}"><title>${esc(label)}</title>${body}</g>`; };
    const wrap = (body, extra = {}) => ({ svg: `<svg class="cplot" width="${Math.round(W)}" height="${Math.round(H)}" viewBox="0 0 ${Math.round(W)} ${Math.round(H)}">${body}</svg>`, marks, ...extra });
    const polar = (cx, cy) => (r, t) => `${f1(cx + r * Math.cos(t))},${f1(cy + r * Math.sin(t))}`;

    if (data.kind === "pie") {
      const cx = W / 2, cy = H / 2, R = Math.max(20, Math.min(W / 2 - (choice.labels ? 44 : 6), H / 2 - (choice.labels ? 20 : 6)));
      const r0 = (R * Math.max(0, Math.min(90, data.donut))) / 100, P = polar(cx, cy);
      let a = -Math.PI / 2, body = "";
      data.categories.forEach((c, i) => {
        const share = c.values[0] / data.total;
        const b = a + Math.min(share * 2 * Math.PI, 2 * Math.PI - 1e-4);
        const arc = (r, end, way) => `A${f1(r)},${f1(r)} 0 ${b - a > Math.PI ? 1 : 0} ${way} ${end}`;
        const d = r0 > 0 ? `M${P(R, a)}${arc(R, P(R, b), 1)}L${P(r0, b)}${arc(r0, P(r0, a), 0)}Z` : `M${f1(cx)},${f1(cy)}L${P(R, a)}${arc(R, P(R, b), 1)}Z`;
        const name = c.other ? (c.label || words.other) : nameOf(c.label);
        const pct = `${number(Math.round(share * 1000) / 10)}%`;
        const t = (a + b) / 2, side = Math.cos(t);
        body += mark(put("percent", name, number(c.values[0]), pct), c.where, `<path d="${d}" fill="${colour(i)}" stroke="var(--surface)"/>`, { colour: colour(i), name });
        if (choice.labels && share > 0.03) body += `<text x="${f1(cx + (R + 8) * side)}" y="${f1(cy + (R + 10) * Math.sin(t) + 4)}" text-anchor="${side > 0.2 ? "start" : side < -0.2 ? "end" : "middle"}">${esc(pct)}</text>`;
        a = b;
      });
      return wrap(body);
    }

    if (data.kind === "gauge") {
      const lo = Number.isFinite(choice.min) ? choice.min : Math.min(0, data.value, Number.isFinite(data.low) ? data.low : 0);
      const top = Math.max(data.value, Number.isFinite(data.top) && choice.stat !== "sum" ? data.top : data.value, lo + 1);
      const hi = Number.isFinite(choice.max) ? choice.max : ticks(lo, top, 4).pop();
      const R = Math.max(24, Math.min(W / 2 - 12, H - 40)), r = R * 0.7, cx = W / 2, cy = Math.min(H - 24, (H + R) / 2 - 4), P = polar(cx, cy);
      const at = Math.PI * (1 + Math.max(0, Math.min(1, (data.value - lo) / ((hi - lo) || 1))));
      const arc = (t0, t1, fill) => `<path d="M${P(R, t0)}A${f1(R)},${f1(R)} 0 0 1 ${P(R, t1)}L${P(r, t1)}A${f1(r)},${f1(r)} 0 0 0 ${P(r, t0)}Z" fill="${fill}"/>`;
      return wrap(`${arc(Math.PI, 2 * Math.PI, "var(--surface-3)")}${mark(number(data.value), "", at > Math.PI + 0.001 ? arc(Math.PI, at, colour(0)) : "")}
        <text class="cbig" x="${f1(cx)}" y="${f1(cy - 4)}" text-anchor="middle">${esc(number(data.value))}</text>
        <text x="${f1(cx - (R + r) / 2)}" y="${f1(cy + 16)}" text-anchor="middle">${esc(number(lo))}</text>
        <text x="${f1(cx + (R + r) / 2)}" y="${f1(cy + 16)}" text-anchor="middle">${esc(number(hi))}</text>`);
    }

    if (data.kind === "radar") {
      const n = data.categories.length, cx = W / 2, cy = H / 2, R = Math.max(20, Math.min(W / 2 - 50, H / 2 - 24));
      const scale = ticks(0, Math.max(0, ...data.categories.flatMap(c => c.values.map(v => Number(v) || 0))) || 1, 3), hi = scale[scale.length - 1];
      const P = (v, i) => { const t = -Math.PI / 2 + (i / n) * 2 * Math.PI, q = (R * Math.max(0, v)) / hi; return [cx + q * Math.cos(t), cy + q * Math.sin(t)]; };
      const shape = at => data.categories.map((c, i) => P(at(c), i).map(f1).join(",")).join(" ");
      let body = scale.filter(v => v > 0).map(v => `<polygon points="${shape(() => v)}" class="cring"/><text x="${f1(cx + 3)}" y="${f1(cy - (R * v) / hi + 12)}">${esc(number(v))}</text>`).join("");
      data.categories.forEach((c, i) => {
        const [x, y] = P(hi * 1.09, i), side = x > cx + 5 ? "start" : x < cx - 5 ? "end" : "middle";
        const room = side === "start" ? W - x : side === "end" ? x : W / 2;
        body += `<text x="${f1(x)}" y="${f1(y + 4)}" text-anchor="${side}">${esc(cut(nameOf(c.label), Math.max(3, Math.floor(room / LETTER))))}</text>`;
      });
      data.series.forEach((s, si) => {
        const c = s.colour || colour(si);
        body += `<polygon points="${shape(k => Number(k.values[si]) || 0)}" fill="${c}" fill-opacity=".18" stroke="${c}" stroke-width="2"/>`;
        data.categories.forEach((k, i) => {
          const v = Number(k.values[si]) || 0, [x, y] = P(v, i);
          body += mark(data.series.length > 1 ? put("series", nameOf(k.label), s.name, number(v)) : put("value", nameOf(k.label), number(v)), and(k.where, s.where), `<circle cx="${f1(x)}" cy="${f1(y)}" r="4" fill="${c}"/>`);
        });
      });
      return wrap(body);
    }

    // Everything else stands on two axes.
    const { kind } = data;
    const flat = choice.rotated && (kind === "bar" || kind === "box");
    const heat = kind === "heat";
    const cats = kind === "box" ? data.boxes.map(b => (b.series ? `${nameOf(b.label)} · ${b.series}` : nameOf(b.label))) : data.categories ? data.categories.map(c => nameOf(c.label)) : null;
    const rowNames = heat ? data.ys.map(y => nameOf(y.label)) : flat ? cats : null;
    const under = heat ? data.xs.map(x => nameOf(x.label)) : flat ? null : cats;
    const most = names => Math.max(...names.map(n => n.length));
    const bars = data.series ? data.series.map((s, i) => ({ ...s, i })).filter(s => s.kind === "bar") : [];
    const lines = data.series ? data.series.map((s, i) => ({ ...s, i })).filter(s => s.kind !== "bar") : [];
    const stack = data.series && choice.stacked !== "sideBySide" ? choice.stacked : null;
    const values = data.series ? data.categories.flatMap(c => data.series.map((_, i) => num(c.values[i])).filter(v => v !== null)) : [];
    const log = choice.log && !stack && values.some(v => v > 0);
    const spans = stack ? data.categories.map(c => {
      const total = data.series.reduce((t, _, i) => t + Math.abs(Number(c.values[i]) || 0), 0) || 1;
      let up = 0, down = 0;
      return data.series.map((_, i) => {
        const v = (Number(c.values[i]) || 0) * (stack === "stacked100" ? 100 / total : 1);
        const from = v >= 0 ? up : down;
        if (v >= 0) up += v; else down += v;
        return [from, from + v];
      });
    }) : null;

    let lo = 0, hi = 1, scale = [];
    let tick = number;
    if (!heat) {
      const all = kind === "histogram" ? [0, ...data.bins] : kind === "scatter" ? data.points.map(p => p.y) : kind === "box" ? data.boxes.flatMap(b => [b.lo, b.hi]) : [0, ...(stack ? spans.flat(2) : values)];
      lo = all.reduce((m, v) => Math.min(m, v), Infinity); hi = all.reduce((m, v) => Math.max(m, v), -Infinity);
      if (stack === "stacked100") { scale = lo < 0 ? [-100, -50, 0, 50, 100] : [0, 25, 50, 75, 100]; tick = v => `${number(v)}%`; }
      else if (log) {
        const positive = values.filter(v => v > 0);
        const a = Math.floor(Math.log10(Math.min(...positive))), b = Math.max(a + 1, Math.ceil(Math.log10(Math.max(...positive))));
        scale = Array.from({ length: b - a + 1 }, (_, i) => 10 ** (a + i));
      } else {
        if (Number.isFinite(choice.min)) lo = choice.min;
        if (Number.isFinite(choice.max)) hi = choice.max;
        scale = ticks(lo, hi, (flat ? W : H) < 200 ? 3 : 5);
        if (kind === "histogram" || choice.stat === "count") { const whole = scale.filter(v => Number.isInteger(v)); if (whole.length > 1) scale = whole; }
        if (!Number.isFinite(choice.min)) lo = scale[0];
        if (!(Number.isFinite(choice.max) && choice.max > lo)) hi = Math.max(scale[scale.length - 1], lo + 1e-9);
        scale = scale.filter(v => v >= lo && v <= hi);
      }
      if (log || stack === "stacked100") { lo = scale[0]; hi = scale[scale.length - 1]; }
    }

    const left = rowNames ? Math.min(W * 0.35, Math.min(24, most(rowNames)) * LETTER + 12) : Math.max(0, ...scale.map(v => tick(v).length)) * 7 + 10;
    const xWords = flat ? choice.yTitle : choice.xTitle, yWords = flat ? choice.xTitle : choice.yTitle;
    let pl = left + (yWords ? 18 : 0);
    const pr = 14, pt = 14;
    const slots = heat ? data.xs.length : kind === "histogram" ? data.bins.length : cats ? cats.length : 1;
    let iw = Math.max(20, W - pl - pr), band = iw / slots;
    // Names that do not fit their bars are turned, as Map Viewer turns them; what still does not fit is thinned.
    const turned = !!under && most(under) * LETTER + 6 > band;
    if (turned) {
      // The first turned name reaches left of its bar: it is given the room its letters take.
      pl = Math.max(pl, Math.min(48, Math.min(14, under[0].length) * 5 + 4 - band / 2));
      iw = Math.max(20, W - pl - pr); band = iw / slots;
    }
    const pb = 22 + (turned ? Math.min(14, most(under)) * 4.4 : 0) + (xWords ? 16 : 0);
    const ih = Math.max(20, H - pt - pb);
    const rows = heat ? data.ys.length : slots, tall = ih / rows;
    const part = v => { const c = Math.max(lo, Math.min(hi, v)); return log ? (Math.log10(c) - Math.log10(lo)) / (Math.log10(hi) - Math.log10(lo)) : (c - lo) / ((hi - lo) || 1); };
    const X = v => pl + part(v) * iw, Y = v => pt + ih - part(v) * ih;
    const foot = f1(pt + ih + 15);
    let body = "";
    for (const v of scale) {
      const zero = v === 0 ? " zero" : "";
      body += flat ? `<line x1="${f1(X(v))}" x2="${f1(X(v))}" y1="${pt}" y2="${f1(pt + ih)}" class="cgrid${zero}"/><text x="${f1(X(v))}" y="${foot}" text-anchor="middle">${esc(tick(v))}</text>`
        : `<line x1="${f1(pl)}" x2="${f1(pl + iw)}" y1="${f1(Y(v))}" y2="${f1(Y(v))}" class="cgrid${zero}"/><text x="${f1(pl - 6)}" y="${f1(Y(v) + 4)}" text-anchor="end">${esc(tick(v))}</text>`;
    }
    if (yWords) body += `<text class="caxis" transform="translate(12 ${f1(pt + ih / 2)}) rotate(-90)" text-anchor="middle">${esc(cut(yWords, Math.floor(ih / LETTER)))}</text>`;
    if (xWords) body += `<text class="caxis" x="${f1(pl + iw / 2)}" y="${f1(H - 4)}" text-anchor="middle">${esc(cut(xWords, Math.floor(iw / LETTER)))}</text>`;
    if (under) {
      const step = turned ? Math.max(1, Math.ceil(14 / band)) : 1;
      under.forEach((u, i) => {
        if (i % step) return;
        const x = pl + band * i + band / 2;
        body += turned ? `<text transform="translate(${f1(x + 4)} ${f1(pt + ih + 12)}) rotate(-40)" text-anchor="end"><title>${esc(u)}</title>${esc(cut(u, Math.min(14, Math.max(3, Math.floor((x - 2) / 5)))))}</text>`
          : `<text x="${f1(x)}" y="${foot}" text-anchor="middle">${esc(u)}</text>`;
      });
    }
    if (rowNames) rowNames.forEach((r, i) => {
      if (i % Math.max(1, Math.ceil(13 / tall))) return;
      body += `<text x="${f1(pl - 6)}" y="${f1(pt + tall * i + tall / 2 + 4)}" text-anchor="end"><title>${esc(r)}</title>${esc(cut(r, Math.max(2, Math.floor((left - 8) / LETTER))))}</text>`;
    });

    if (heat) {
      const vs = data.cells.map(c => c.v).filter(v => v !== null);
      const a = Math.min(...vs), b = Math.max(...vs);
      const xi = new Map(data.xs.map((x, i) => [x.value, i])), yi = new Map(data.ys.map((y, i) => [y.value, i]));
      for (const c of data.cells) {
        if (c.v === null) continue;
        const i = xi.get(c.x), j = yi.get(c.y);
        body += mark(put("cell", under[i], rowNames[j], number(c.v)), c.where, `<rect x="${f1(pl + band * i + 0.5)}" y="${f1(pt + tall * j + 0.5)}" width="${f1(Math.max(1, band - 1))}" height="${f1(Math.max(1, tall - 1))}" fill="${colour(0)}" fill-opacity="${(0.12 + 0.88 * (b > a ? (c.v - a) / (b - a) : 1)).toFixed(2)}"/>`);
      }
      return wrap(body, { range: [a, b] });
    }

    if (kind === "histogram") {
      const go = { none: v => v, logarithmic: Math.log, squareRoot: Math.sqrt }[data.transform];
      const a = go(data.lo), b = go(data.hi), at = v => pl + (b > a ? (go(v) - a) / (b - a) : 0.5) * iw;
      data.bins.forEach((n, i) => {
        const x = pl + band * i;
        body += mark(put("bin", number(data.edges[i]), number(data.edges[i + 1]), number(n)), data.wheres[i], `<rect class="chit" x="${f1(x)}" y="${pt}" width="${f1(band)}" height="${f1(ih)}"/>${
          n ? `<rect x="${f1(x + 0.5)}" y="${f1(Math.min(Y(n), pt + ih - 1))}" width="${f1(Math.max(1, band - 1))}" height="${f1(Math.max(1, pt + ih - Y(n)))}" fill="${colour(0)}"/>` : ""}`);
      });
      // The least and the greatest are always written; round numbers fill the room between them.
      const marksAt = data.lo === data.hi ? [data.lo] : data.bins.length <= 6 ? data.edges : ticks(data.lo, data.hi, Math.max(2, Math.floor(iw / 90))).filter(v => v > data.lo && v < data.hi && (data.transform !== "logarithmic" || v > 0));
      const written = [];
      for (const v of new Set(data.lo === data.hi ? marksAt : [data.lo, data.hi, ...marksAt])) {
        const w = number(v).length * 6.8, x = Math.max(w / 2, Math.min(W - w / 2, at(v)));
        if (written.some(o => x - w / 2 < o[1] + 6 && x + w / 2 > o[0] - 6)) continue;
        written.push([x - w / 2, x + w / 2]);
        body += `<text x="${f1(x)}" y="${foot}" text-anchor="middle">${esc(number(v))}</text>`;
      }
      const line = (v, name, i, dash) => (v < data.lo || v > data.hi ? "" : `<line class="cover" x1="${f1(at(v))}" x2="${f1(at(v))}" y1="${pt}" y2="${f1(pt + ih)}" stroke="${colour(i)}" stroke-width="2"${dash ? ' stroke-dasharray="4 3"' : ""}><title>${esc(name)}</title></line>`);
      const keys = [];
      const key = (name, i) => { keys.push({ name, colour: colour(i), line: true }); return name; };
      if (choice.mean) body += line(data.mean, key(put("mean", number(data.mean)), 1), 1);
      if (choice.median) body += line(data.median, key(put("median", number(data.median)), 2), 2);
      if (choice.dev) { const name = key(put("dev", number(data.dev)), 3); body += line(data.mean - data.dev, name, 3, true) + line(data.mean + data.dev, name, 3, true); }
      if (choice.normal && data.dev > 0 && data.transform === "none") {
        const width = (data.hi - data.lo) / data.bins.length;
        const bell = v => (data.n * width * Math.exp(-((v - data.mean) ** 2) / (2 * data.dev ** 2))) / (data.dev * Math.sqrt(2 * Math.PI));
        body += `<path class="cover" d="${Array.from({ length: 61 }, (_, i) => { const v = data.lo + ((data.hi - data.lo) * i) / 60; return `${i ? "L" : "M"}${f1(at(v))},${f1(Y(bell(v)))}`; }).join("")}" fill="none" stroke="${colour(4)}" stroke-width="2"/>`;
      }
      return wrap(body, { keys });
    }

    if (kind === "scatter") {
      const least = data.points.reduce((m, p) => Math.min(m, p.x), Infinity), greatest = data.points.reduce((m, p) => Math.max(m, p.x), -Infinity);
      const xs = ticks(least, greatest, Math.max(2, Math.floor(iw / 90)));
      const a = xs[0], b = xs[xs.length - 1], at = v => pl + ((v - a) / ((b - a) || 1)) * iw;
      for (const v of xs) body += `<line x1="${f1(at(v))}" x2="${f1(at(v))}" y1="${pt}" y2="${f1(pt + ih)}" class="cgrid"/><text x="${f1(at(v))}" y="${foot}" text-anchor="middle">${esc(number(v))}</text>`;
      const r = data.points.length > 2000 ? 2 : data.points.length > 300 ? 3 : 4;
      for (const p of data.points) if (p.y >= lo && p.y <= hi) body += mark(put("point", number(p.x), number(p.y)), `${data.oid} = ${Number(p.id)}`, `<circle cx="${f1(at(p.x))}" cy="${f1(Y(p.y))}" r="${r}" fill="${colour(0)}" fill-opacity=".65"/>`);
      if (choice.trend && data.fit) {
        // The line is cut where it leaves the plot, so it is not drawn flat along the top.
        const { slope, intercept } = data.fit;
        let p = a, q = b;
        if (slope) { const e = [(lo - intercept) / slope, (hi - intercept) / slope].sort((m, n) => m - n); p = Math.max(p, e[0]); q = Math.min(q, e[1]); }
        if (q > p) body += `<line class="cover" x1="${f1(at(p))}" y1="${f1(Y(slope * p + intercept))}" x2="${f1(at(q))}" y2="${f1(Y(slope * q + intercept))}" stroke="${colour(1)}" stroke-width="2"/>`;
      }
      return wrap(body);
    }

    const slot = flat ? tall : band, edge = flat ? pt : pl, A = flat ? X : Y;
    if (kind === "box") {
      data.boxes.forEach((b, i) => {
        const w = Math.min(54, slot * 0.6), c = edge + slot * i + slot / 2;
        const long = (p, q, size) => (flat ? `<rect x="${f1(Math.min(A(p), A(q)))}" y="${f1(c - size / 2)}" width="${f1(Math.max(1, Math.abs(A(q) - A(p))))}" height="${f1(size)}"` : `<rect x="${f1(c - size / 2)}" y="${f1(Math.min(A(p), A(q)))}" width="${f1(size)}" height="${f1(Math.max(1, Math.abs(A(q) - A(p))))}"`);
        const across = (v, k) => (flat ? `<line x1="${f1(A(v))}" x2="${f1(A(v))}" y1="${f1(c - k)}" y2="${f1(c + k)}"/>` : `<line x1="${f1(c - k)}" x2="${f1(c + k)}" y1="${f1(A(v))}" y2="${f1(A(v))}"/>`);
        const stem = (p, q) => (flat ? `<line x1="${f1(A(p))}" x2="${f1(A(q))}" y1="${f1(c)}" y2="${f1(c)}"/>` : `<line x1="${f1(c)}" x2="${f1(c)}" y1="${f1(A(p))}" y2="${f1(A(q))}"/>`);
        const dot = v => `<circle cx="${f1(flat ? A(v) : c)}" cy="${f1(flat ? c : A(v))}" r="2.5" fill="none"/>`;
        body += mark(put("box", cats[i], number(b.q2), number(b.q1), number(b.q3), number(b.lo), number(b.hi)), b.where,
          `<g stroke="var(--ink)" stroke-width="1.3">${stem(b.from, b.q1)}${stem(b.q3, b.to)}${across(b.from, w / 4)}${across(b.to, w / 4)}${long(b.q1, b.q3, w)} fill="${colour(0)}" fill-opacity=".55"/>${across(b.q2, w / 2)}${b.far.map(dot).join("")}</g>`);
      });
      return wrap(body);
    }

    // Bar, line and combo.
    const beside = stack ? 1 : Math.max(1, bars.length);
    const thick = Math.min(60, slot * 0.8) / beside;
    const zero = log ? lo : Math.max(lo, Math.min(hi, 0));
    const label = (c, s, v) => (data.series.length > 1 ? put("series", nameOf(c.label), s.name, number(v)) : put("value", nameOf(c.label), number(v)));
    data.categories.forEach((c, ci) => bars.forEach((s, bi) => {
      const v = num(c.values[s.i]);
      if (v === null) return;
      const [p, q] = stack ? spans[ci][s.i] : [zero, v];
      const start = edge + slot * ci + (slot - thick * beside) / 2 + (stack ? 0 : bi * thick);
      const len = Math.max(1, Math.abs(A(q) - A(p))), near = Math.min(A(p), A(q)), size = Math.max(1, thick - (thick > 4 ? 1 : 0));
      const written = number(v);
      // A value too small to point at has the room around it: its whole place in the row, or eight pixels where others share it.
      const alone = !stack && beside === 1, reach = alone ? 0 : Math.max(0, 8 - len) / 2;
      const hit = alone ? (flat ? `x="${f1(pl)}" y="${f1(start)}" width="${f1(iw)}" height="${f1(size)}"` : `x="${f1(start)}" y="${pt}" width="${f1(size)}" height="${f1(ih)}"`)
        : flat ? `x="${f1(near - reach)}" y="${f1(start)}" width="${f1(len + 2 * reach)}" height="${f1(size)}"` : `x="${f1(start)}" y="${f1(near - reach)}" width="${f1(size)}" height="${f1(len + 2 * reach)}"`;
      body += mark(label(c, s, v), and(c.where, s.where), `${alone || reach ? `<rect class="chit" ${hit}/>` : ""}<rect ${flat ? `x="${f1(near)}" y="${f1(start)}" width="${f1(len)}" height="${f1(size)}"` : `x="${f1(start)}" y="${f1(near)}" width="${f1(size)}" height="${f1(len)}"`} fill="${s.colour || colour(s.i)}"/>`);
      if (choice.labels && !stack && (flat ? thick >= 12 : thick >= written.length * 6.2)) {
        body += flat ? `<text x="${f1(Math.min(W - written.length * LETTER, A(q) + 4))}" y="${f1(start + thick / 2 + 4)}">${esc(written)}</text>`
          : `<text x="${f1(start + thick / 2)}" y="${f1(Math.max(11, Math.min(A(q), A(zero)) - 4))}" text-anchor="middle">${esc(written)}</text>`;
      }
    }));
    for (const s of lines) {
      const c = s.colour || colour(s.i);
      // A missing value breaks the line: joining over it would draw a value nobody measured.
      const runs = [[]];
      data.categories.forEach((k, ci) => {
        const v = num(k.values[s.i]);
        if (v === null) { if (runs[runs.length - 1].length) runs.push([]); return; }
        runs[runs.length - 1].push([pl + band * ci + band / 2, Y(stack ? spans[ci][s.i][1] : v), ci]);
      });
      for (const run of runs.filter(r => r.length)) {
        const d = s.smooth ? smooth(run) : run.map((p, i) => `${i ? "L" : "M"}${f1(p[0])},${f1(p[1])}`).join("");
        if (s.area) {
          // Stacked areas rest on the one below, not on zero, so the colours do not lie over each other.
          const bed = stack ? run.map(p => [p[0], Y(spans[p[2]][s.i][0])]).reverse() : [[run[run.length - 1][0], Y(zero)], [run[0][0], Y(zero)]];
          body += `<path d="${d}${bed.map(p => `L${f1(p[0])},${f1(p[1])}`).join("")}Z" fill="${c}" fill-opacity=".25"/>`;
        }
        body += `<path d="${d}" fill="none" stroke="${c}" stroke-width="2" stroke-linejoin="round"/>`;
      }
      for (const [x, y, ci] of runs.flat()) {
        const k = data.categories[ci];
        body += mark(label(k, s, num(k.values[s.i])), and(k.where, s.where), `<circle class="chit" cx="${f1(x)}" cy="${f1(y)}" r="8"/><circle cx="${f1(x)}" cy="${f1(y)}" r="${data.categories.length > 60 ? 1.5 : 3.5}" fill="${c}"/>`);
      }
    }
    return wrap(body);
  }

  /** A curve through every point that never passes a point's own height between two (monotone cubic, Fritsch–Carlson). */
  function smooth(pts) {
    const n = pts.length;
    if (n < 3) return pts.map((p, i) => `${i ? "L" : "M"}${f1(p[0])},${f1(p[1])}`).join("");
    const m = [], t = [];
    for (let i = 0; i < n - 1; i++) m.push((pts[i + 1][1] - pts[i][1]) / ((pts[i + 1][0] - pts[i][0]) || 1));
    t[0] = m[0]; t[n - 1] = m[n - 2];
    for (let i = 1; i < n - 1; i++) t[i] = m[i - 1] * m[i] <= 0 ? 0 : (2 * m[i - 1] * m[i]) / (m[i - 1] + m[i]);
    let d = `M${f1(pts[0][0])},${f1(pts[0][1])}`;
    for (let i = 0; i < n - 1; i++) {
      const h = (pts[i + 1][0] - pts[i][0]) / 3;
      d += `C${f1(pts[i][0] + h)},${f1(pts[i][1] + t[i] * h)} ${f1(pts[i + 1][0] - h)},${f1(pts[i + 1][1] - t[i + 1] * h)} ${f1(pts[i + 1][0])},${f1(pts[i + 1][1])}`;
    }
    return d;
  }

  const HEADS = { category: "Category", value: "Value", from: "From", to: "To", count: "Count", min: "Minimum", q1: "First quartile", median: "Median", q3: "Third quartile", max: "Maximum", mean: "Mean", other: "Other", none: "No value" };

  /** The chart's values as a table: `{ head: [], rows: [[]] }`. */
  function table(chart, data, heads = {}) {
    const h = { ...HEADS, ...heads };
    const name = v => (v === null || v === undefined || v === "" ? h.none : v);
    if (data.kind === "histogram") return { head: [h.from, h.to, h.count], rows: data.bins.map((n, i) => [data.edges[i], data.edges[i + 1], n]) };
    if (data.kind === "scatter") { const c = choiceOf(chart); return { head: [c.x, c.y[0]], rows: data.points.map(p => [p.x, p.y]) }; }
    if (data.kind === "box") return { head: [h.category, h.count, h.min, h.q1, h.median, h.q3, h.max, h.mean], rows: data.boxes.map(b => [b.series ? `${name(b.label)} · ${b.series}` : name(b.label), b.n, b.lo, b.q1, b.q2, b.q3, b.hi, b.mean]) };
    if (data.kind === "gauge") return { head: [h.value], rows: [[data.value]] };
    if (data.kind === "heat") {
      const at = new Map(data.cells.map(c => [JSON.stringify([c.x, c.y]), c.v]));
      return { head: [h.category, ...data.xs.map(x => name(x.label))], rows: data.ys.map(y => [name(y.label), ...data.xs.map(x => at.get(JSON.stringify([x.value, y.value])) ?? "")]) };
    }
    return { head: [h.category, ...(data.series.length > 1 ? data.series.map(s => s.name) : [h.value])], rows: data.categories.map(c => [c.other ? (c.label || h.other) : name(c.label), ...data.series.map((_, i) => c.values[i] ?? "")]) };
  }

  const API = { KINDS, STATS, UNITS, MOST_SERIES, MOST_CATEGORIES, kindOf, choiceOf, apply, first, missing, read, draw, table, ticks, fitLine, periodStart, periodNext, periodLabel,
    colour, splitOf, categoryFields, numberFields, fieldOf, isDate, and, equals, textOf };
  if (typeof module === "object" && module.exports) module.exports = API;
  else root.GraticulaCharts = API;
})(typeof self !== "undefined" ? self : this);
