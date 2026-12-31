/*
  Map Viewer's Charts tool — ADR-367. The right panel lists the selected layer's charts, adds one and sets it up; the
  chart itself is drawn under the map, where the table is, and follows the layer's filter, the time window and — when
  asked — the map's view. A value picked in the chart shows its features on the map.

  chart-core.js is what a chart means; this file draws the panel and listens. The charts are the operational layer's
  own `charts`, saved with the map, so ArcGIS Map Viewer opens them and its charts open here.

  Every name here starts with `wmch`: Studio's classic scripts share one namespace.
*/
"use strict";

const WMCH = window.GraticulaCharts;
const wmchT = (key, ...values) => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(key, ...values)
  : String(key).replace(/\{(\d+)\}/g, (_, i) => String(values[Number(i)] ?? "")));

const WMCH_KINDS = { bar: "Bar chart", line: "Line chart", combo: "Combo chart", pie: "Pie chart", histogram: "Histogram", scatter: "Scatterplot",
  box: "Box plot", gauge: "Gauge", heat: "Heat chart", radar: "Radar chart" };
const WMCH_STATS = { count: "Count", sum: "Sum", avg: "Average", min: "Minimum", max: "Maximum", no_aggregation: "No aggregation" };
const WMCH_UNITS = { hours: "Hours", days: "Days", weeks: "Weeks", months: "Months", quarters: "Quarters", years: "Years" };
/** How many features a picked value shows on the map; the line says when there are more. */
const WMCH_SHOWN = 2000;

/** The chart open under the map, and the chart being set up in the panel. */
const wmch = { layer: null, id: null, turn: 0, data: null, marks: [], picked: new Set(), byExtent: false, asTable: false, editing: null, selfMove: false, sized: null, said: "" };

const wmchChartsOf = layer => (Array.isArray(layer && layer.charts) ? layer.charts.filter(c => c && typeof c === "object") : []);
const wmchInfo = layer => (wmRuntime.get(layer) || {}).info || {};
const wmchFind = (layer, id) => wmchChartsOf(layer).find(c => String(c.id) === String(id)) || null;
const wmchReader = () => document.body.classList.contains("reader");
const wmchOid = info => info.objectIdField || "objectid";

function wmchNumber(v) {
  if (v === null || v === undefined || v === "" || !Number.isFinite(Number(v))) return String(v ?? "");
  const n = Number(v), size = Math.abs(n);
  const language = document.documentElement.lang || undefined;
  return n.toLocaleString(language, size !== 0 && size < 0.01 ? { maximumSignificantDigits: 3 } : { maximumFractionDigits: size >= 1000 ? 0 : 2 });
}

/** What a chart is called: its title, or what it shows where it has none, as Map Viewer names an untitled one. */
function wmchName(layer, chart) {
  const title = WMCH.textOf(chart.title).trim();
  if (title) return title;
  const c = WMCH.choiceOf(chart);
  if (!c.kind) return wmchT("Chart");
  const fields = wmchInfo(layer).fields || [];
  if (WMCH.missing(c, fields)) return wmchT(WMCH_KINDS[c.kind]);
  const alias = n => { const f = WMCH.fieldOf(fields, n); return (f && f.alias) || n; };
  if (c.kind === "histogram") return wmchT("Distribution of {0}", alias(c.x));
  if (c.kind === "scatter") return wmchT("{0} plotted against {1}", alias(c.y[0] || ""), alias(c.x));
  if (c.kind === "box") return wmchT("Distribution of {0}", c.y.map(alias).join(", "));
  const what = wmchMeasure(layer, c);
  const by = c.kind === "heat" ? wmchT("{0} grouped by {1} and {2}", what, alias(c.x), alias(c.second)) : wmchT("{0} grouped by {1}", what, alias(c.x));
  return c.kind === "gauge" ? what : c.split ? wmchT("{0}, split by {1}", by, alias(c.split)) : by;
}

/** What a chart measures, in words: a count, a statistic of a field, or the field itself. */
function wmchMeasure(layer, c) {
  const fields = wmchInfo(layer).fields || [];
  const alias = n => { const f = WMCH.fieldOf(fields, n); return (f && f.alias) || n; };
  return c.stat === "count" ? wmchT("Count") : c.stat === "no_aggregation" ? c.y.map(alias).join(", ") : wmchT("{0} of {1}", wmchT(WMCH_STATS[c.stat] || c.stat), c.y.map(alias).join(", "));
}

/** What the two axes show, for a chart whose author gave them no titles. */
function wmchAxes(layer, c) {
  const fields = wmchInfo(layer).fields || [];
  const alias = n => { const f = WMCH.fieldOf(fields, n); return (f && f.alias) || n || ""; };
  if (c.kind === "histogram") return { x: alias(c.x), y: wmchT("Count") };
  if (c.kind === "scatter") return { x: alias(c.x), y: alias(c.y[0]) };
  if (c.kind === "box") return { x: alias(c.x), y: c.y.map(alias).join(", ") };
  return { x: alias(c.x), y: c.kind === "heat" ? alias(c.second) : wmchMeasure(layer, c) };
}

// ------------------------------------------------------------------------------------------------- the right panel

function wmchPanel(layer) {
  const charts = wmchChartsOf(layer);
  const editing = wmch.editing && wmch.editing.layer === layer.id ? wmchFind(layer, wmch.editing.id) : null;
  if (editing && !wmchReader()) return wmchEditor(layer, editing);
  const k = wmEscape(layer.id);
  const rows = charts.map((chart, i) => {
    const id = wmEscape(chart.id), kind = WMCH.kindOf(chart), open = wmch.layer === layer && String(wmch.id) === String(chart.id);
    const name = wmchName(layer, chart);
    return `<li class="wmch-row"><div class="wmch-said"><b translate="no">${wmEscape(name)}</b><span class="lkind">${wmEscape(kind ? WMCH_KINDS[kind] : "A kind of chart this viewer does not draw")}</span></div>
      <div class="wmch-acts">
        ${kind ? `<button type="button" class="tiny" data-wmch="show" data-chart="${id}" data-focus="wmch-show-${id}" aria-pressed="${open}">${open ? "Hide" : "Show"}<span class="sr" translate="no"> ${wmEscape(name)}</span></button>` : ""}
        ${wmchReader() ? "" : `${kind ? `<button type="button" class="tiny" data-wmch="edit" data-chart="${id}" data-focus="wmch-edit-${id}">Edit<span class="sr" translate="no"> ${wmEscape(name)}</span></button>
        <button type="button" class="tiny" data-wmch="copy" data-chart="${id}" data-focus="wmch-copy-${id}">Duplicate<span class="sr" translate="no"> ${wmEscape(name)}</span></button>` : ""}
        <button type="button" class="tiny danger" data-wmch="remove" data-chart="${id}" data-focus="wmch-remove-${id}" data-focus-fallback="${charts[i + 1] ? `wmch-remove-${wmEscape(charts[i + 1].id)}` : "wmch-add-bar"}">Remove<span class="sr" translate="no"> ${wmEscape(name)}</span></button>`}
      </div></li>`;
  }).join("");
  return `<div class="wmch" data-layer="${k}">
    ${charts.length ? `<ul class="wmch-list">${rows}</ul>` : `<p class="lnone">${wmchReader() ? "This layer has no charts." : "This layer has no charts yet. Choose a kind to add one; it is saved with the map."}</p>`}
    ${wmchReader() ? "" : `<h3 class="wmch-head">Add a chart</h3>
    <div class="wmch-kinds">${WMCH.KINDS.map(kind => `<button type="button" data-wmch="add" data-kind="${kind}" data-focus="wmch-add-${kind}">${wmchPicture(kind)}<span>${WMCH_KINDS[kind]}</span></button>`).join("")}</div>`}
  </div>`;
}

/** Each kind's small picture. */
function wmchPicture(kind) {
  const inside = {
    bar: '<path d="M4 20V11h4v9M10 20V5h4v15M16 20v-6h4v6"/>', line: '<path d="M3 17l6-7 4 4 8-9"/>',
    pie: '<circle cx="12" cy="12" r="8.5"/><path d="M12 3.5V12l6.5 5.5"/>', histogram: '<path d="M3 20v-4h4v4M7 20v-9h4v9M11 20V5h4v15M15 20v-7h4v7"/>',
    scatter: '<circle cx="6" cy="17" r="1.3"/><circle cx="10" cy="12" r="1.3"/><circle cx="14" cy="14" r="1.3"/><circle cx="17" cy="7" r="1.3"/><circle cx="8" cy="7" r="1.3"/>',
    box: '<path d="M12 3v5M12 16v5M7 8h10v8H7zM7 12h10M9 3h6M9 21h6"/>', gauge: '<path d="M3 17a9 9 0 0 1 18 0M12 17l4-6"/>',
    heat: '<path d="M4 4h16v16H4zM4 12h16M12 4v16M8 4v16M16 4v16"/>', radar: '<path d="M12 3l9 7-3.500 10h-11L3 10zM12 8l4 3-1.500 5h-5L8 11z"/>',
  }[kind] || "";
  return `<svg class="i" viewBox="0 0 24 24" aria-hidden="true" focusable="false">${inside}</svg>`;
}

function wmchEditor(layer, chart) {
  const c = WMCH.choiceOf(chart);
  const fields = (wmchInfo(layer).fields || []);
  const cats = WMCH.categoryFields(fields), nums = WMCH.numberFields(fields);
  const xf = WMCH.fieldOf(fields, c.x);
  const { kind } = c;
  let n = 0;
  const control = (set, label, body) => { const id = `wmch-f-${set}-${n++}`; return `<div class="wmch-f"><label class="field" for="${id}">${label}</label>${body(id)}</div>`; };
  const select = (set, label, options, value) => control(set, label, id => `<select id="${id}" data-wmch-set="${set}" data-focus="${id}">${
    options.map(([v, words, own]) => `<option value="${wmEscape(v)}"${String(v) === String(value ?? "") ? " selected" : ""}${own ? ' translate="no"' : ""}>${wmEscape(words)}</option>`).join("")}</select>`);
  const names = (all, none) => [...(none ? [["", none]] : []), ...all.map(f => [f.name, f.alias || f.name, true])];
  const check = (set, label, on) => `<label class="check"><input type="checkbox" id="wmch-c-${set}" data-wmch-set="${set}" data-focus="wmch-c-${set}"${on ? " checked" : ""}> ${label}</label>`;
  const type = (set, label, value, extra = 'type="text" maxlength="250"') => control(set, label, id => `<input ${extra} id="${id}" data-wmch-set="${set}" data-focus="${id}" value="${wmEscape(value ?? "")}">`);
  const group = (title, body) => `<fieldset class="wmch-g"><legend>${title}</legend>${body}</fieldset>`;
  const several = label => `<fieldset class="wmch-many"><legend class="field">${label}</legend>${nums.length ? nums.map(f => `<label class="check"><input type="checkbox" id="wmch-y-${wmEscape(f.name)}" data-wmch-y="${wmEscape(f.name)}"
    data-focus="wmch-y-${wmEscape(f.name)}"${c.y.includes(f.name) ? " checked" : ""}> <span translate="no">${wmEscape(f.alias || f.name)}</span></label>`).join("") : '<p class="hint">This layer has no number fields.</p>'}</fieldset>`;
  const stats = (plain = false) => select("stat", "Statistic", [...WMCH.STATS, ...(plain ? ["no_aggregation"] : [])].map(s => [s, WMCH_STATS[s]]), c.stat);
  const counted = c.stat === "count";

  let data = "";
  if (kind === "histogram") data = select("x", "Number field", names(nums, c.x ? null : "Choose a field"), c.x) + type("bins", "Number of bins", c.bins, 'type="number" min="1" max="256" step="1"')
    + select("transform", "Transformation", [["none", "None"], ["logarithmic", "Logarithm"], ["squareRoot", "Square root"]], c.transform);
  else if (kind === "scatter") data = select("x", "Horizontal axis number", names(nums, c.x ? null : "Choose a field"), c.x) + select("y0", "Vertical axis number", names(nums, c.y[0] ? null : "Choose a field"), c.y[0]);
  else if (kind === "box") data = several("Number fields") + select("x", "Category", names(cats.filter(f => !nums.includes(f)), "None"), c.x);
  else if (kind === "gauge") data = stats() + (counted ? "" : select("y0", "Number field", names(nums, c.y[0] ? null : "Choose a field"), c.y[0]));
  else {
    data = select("x", kind === "heat" ? "Column category" : "Category", names(cats, c.x ? null : "Choose a field"), c.x);
    if (kind === "heat") data += select("second", "Row category", names(cats, c.second ? null : "Choose a field"), c.second);
    if ((WMCH.isDate(xf) && ["bar", "line", "combo", "pie", "heat"].includes(kind)) || (kind === "heat" && WMCH.isDate(WMCH.fieldOf(fields, c.second)))) data += select("unit", "Group dates by", [["", "Each date"], ...WMCH.UNITS.map(u => [u, WMCH_UNITS[u]])], c.unit)
      + (c.unit ? type("size", "Periods in each group", c.size, 'type="number" min="1" max="100" step="1"') : "");
    data += stats(kind === "bar" || kind === "line" || kind === "pie");
    if (!counted) data += c.split || kind === "pie" || kind === "heat" ? select("y0", "Number field", names(nums, c.y[0] ? null : "Choose a field"), c.y[0]) : several("Number fields");
    if (["bar", "line", "radar"].includes(kind) && c.stat !== "no_aggregation") data += select("split", "Split by", names(cats.filter(f => !WMCH.isDate(f) && f.name !== c.x), "None"), c.split);
  }

  const numberBox = (set, label, v) => type(set, label, v === null ? "" : v, 'type="number" step="any" placeholder="Automatic"');
  let look = "";
  if (["bar", "line", "pie", "radar", "combo"].includes(kind)) look += select("sort", "Order", [["category-asc", "Category, A to Z"], ["category-desc", "Category, Z to A"], ["value-desc", "Value, largest first"], ["value-asc", "Value, smallest first"]], c.sort);
  if (["bar", "line", "combo"].includes(kind) && chart.series.length > 1) look += select("stacked", "Series", [["sideBySide", kind === "line" ? "Separate" : "Side by side"], ["stacked", "Stacked"], ["stacked100", "Stacked to 100%"]], c.stacked);
  if (kind === "pie") look += type("donut", "Hole in the middle, percent", c.donut, 'type="number" min="0" max="90" step="5"') + type("group", "Put slices under this percent together", c.group || "", 'type="number" min="0" max="50" step="any" placeholder="None"');
  if (kind === "bar" || kind === "box") look += check("rotated", "Horizontal", c.rotated);
  if (kind === "line") look += check("area", "Fill under the line", c.area) + check("smooth", "Smooth line", c.smooth);
  if (kind === "box") look += check("outliers", "Show outliers", c.outliers);
  if (kind === "scatter") look += check("trend", "Show the trend line", c.trend);
  if (kind === "histogram") look += check("mean", "Show the mean", c.mean) + check("median", "Show the median", c.median) + check("dev", "Show the standard deviation", c.dev) + check("normal", "Show a normal curve", c.normal);
  if (["bar", "pie", "combo"].includes(kind)) look += check("labels", "Show values on the chart", c.labels);
  if (["bar", "line", "pie", "radar", "combo", "histogram", "heat"].includes(kind)) look += check("legend", "Show the legend", c.legend);

  let words = type("title", "Title", c.title) + type("subtitle", "Subtitle", c.subtitle) + type("footer", "Note under the chart", c.footer);
  if (!["pie", "gauge", "radar"].includes(kind)) words += type("xTitle", "Horizontal axis title", c.xTitle) + type("yTitle", "Vertical axis title", c.yTitle);
  let axis = "";
  if (!["pie", "heat", "radar"].includes(kind)) axis = `<div class="wmch-two">${numberBox("min", "From", c.min)}${numberBox("max", "To", c.max)}</div>${["bar", "line", "combo"].includes(kind) ? check("log", "Logarithmic", c.log) : ""}`;

  return `<div class="wmch wmch-edit" data-layer="${wmEscape(layer.id)}">
    <button type="button" class="linkbtn" data-wmch="back" data-focus="wmch-back">Back to the list of charts</button>
    <p class="lkind">${WMCH_KINDS[kind]}</p>
    ${group("Data", data)}${group("Text", words)}${look ? group("Appearance", look) : ""}${axis ? group("Value axis", axis) : ""}
  </div>`;
}

/** The split field's values, the most frequent first, and their names; read once for each change of the field. */
async function wmchSplitValues(layer, field) {
  const info = wmchInfo(layer);
  const got = await wmFetch(`${layer.url}/query?` + wmParams({ where: wmWhere(layer), groupByFieldsForStatistics: field, returnGeometry: false, f: "json",
    outStatistics: JSON.stringify([{ statisticType: "count", onStatisticField: wmchOid(info), outStatisticFieldName: "n" }]), orderByFields: "n DESC", resultRecordCount: WMCH.MOST_SERIES + 1 }));
  const values = ((got && got.features) || []).map(f => { const a = f.attributes || {}; const k = Object.keys(a).find(x => x.toLowerCase() === field.toLowerCase()); return k ? a[k] : null; });
  return { values: values.slice(0, WMCH.MOST_SERIES), more: values.length > WMCH.MOST_SERIES, names: Object.fromEntries(values.filter(v => v !== null).map(v => [v, String(wmCodedName(info, field, v))])) };
}

/** Writes the editor's choices into the layer's chart, marks the map changed and draws the chart again. */
async function wmchWrite(layer, chart, choice) {
  const info = wmchInfo(layer);
  const id = chart ? chart.id : `chart-${wmNewId()}`;
  let split = { values: [], names: {} };
  const was = chart ? WMCH.choiceOf(chart) : null;
  if (choice.split && was && was.split === choice.split && was.kind === choice.kind) {
    // The same split keeps its series: a title typed under a filter must not drop the ones the filter hides.
    for (const s of chart.series) { const v = WMCH.splitOf(s.query.where).value; split.values.push(v); if (v !== null) split.names[v] = s.name; }
  } else if (choice.split) {
    // What is chosen while the values are read is added to this choice, not to the chart as it was before it.
    wmch.pending = { id, choice };
    const turn = wmch.writing = (wmch.writing || 0) + 1;
    try { split = await wmchSplitValues(layer, choice.split); } catch (e) { wmch.pending = null; wmchSay(wmchT("The values of that field could not be read: {0}", e.message), true); wmDrawSide(); return; }
    if (turn !== wmch.writing) return;
    wmch.pending = null;
  }
  const next = WMCH.apply(chart, choice, { fields: info.fields || [], objectIdField: wmchOid(info), values: split.values, names: split.names, id, countName: wmchT("Count"), noValue: wmchT("No value") });
  const charts = Array.isArray(layer.charts) ? layer.charts : (layer.charts = []);
  const at = charts.findIndex(c => c && String(c.id) === String(id));
  if (at >= 0) charts[at] = next; else charts.push(next);
  wmMarkDirty();
  wmch.editing = { layer: layer.id, id };
  wmDrawSide();
  // Words and appearance change nothing that was read or picked; anything else may give a mark another meaning.
  const same = was && wmch.layer === layer && String(wmch.id) === String(id) && wmch.data && wmch.data.kind && !wmch.data.need && !wmch.data.empty
    && Object.keys(choice).every(k => WMCH_LOOKS.has(k) || JSON.stringify(choice[k]) === JSON.stringify(was[k]));
  if (same) {
    wm$("chartTitle").textContent = wmchName(layer, next);
    wmchDraw();
    if (!wmch.picked.size) wmSayIn("chartStatus", wmchSummary(next, wmch.data));
    return;
  }
  if (wmch.layer === layer && String(wmch.id) === String(id)) wmchForget();
  await wmchOpen(layer, id, false);
}

/** The choices that change how a chart looks and not what it shows. */
const WMCH_LOOKS = new Set(["title", "subtitle", "footer", "xTitle", "yTitle", "min", "max", "log", "rotated", "legend", "labels", "mean", "median", "dev", "normal", "trend"]);

function wmchSay(text, bad = false) {
  const line = wm$("layerToolSays");
  line.textContent = "";
  requestAnimationFrame(() => { line.textContent = text; });
  wmSay(text, bad);
}

wm$("layerTool").addEventListener("click", event => {
  const button = event.target.closest("[data-wmch]");
  const layer = button && wmSelectedLayer();
  if (!layer) return;
  const { wmch: act, chart: id, kind } = button.dataset;
  const chart = id ? wmchFind(layer, id) : null;
  if (act === "back") {
    const was = wmch.editing && wmch.editing.id;
    wmch.editing = null;
    wmDrawSide();
    wm$("layerTool").querySelector(`[data-focus="wmch-edit-${CSS.escape(String(was))}"]`)?.focus();
  } else if (act === "add") {
    const info = wmchInfo(layer);
    wmchWrite(layer, null, WMCH.first(kind, info.fields || [], info.displayField)).then(() => {
      wmchSay(wmchT("Added: {0}. It is drawn under the map.", wmchT(WMCH_KINDS[kind])));
      wm$("layerTool").querySelector('[data-focus="wmch-back"]')?.focus();
    });
  } else if (act === "show") {
    if (wmch.layer === layer && String(wmch.id) === String(id)) wmchClose(false); else wmchOpen(layer, id, true);
  } else if (act === "edit") {
    wmch.editing = { layer: layer.id, id };
    wmDrawSide();
    wm$("layerTool").querySelector('[data-focus="wmch-back"]')?.focus();
    wmchOpen(layer, id, false);
  } else if (act === "copy" && chart) {
    const twin = { ...JSON.parse(JSON.stringify(chart)), id: `chart-${wmNewId()}` };
    layer.charts.splice(layer.charts.indexOf(chart) + 1, 0, twin);
    wmMarkDirty();
    wmDrawSide();
    wmchSay(wmchT("Duplicated: {0}.", wmchName(layer, chart)));
  } else if (act === "remove" && chart) {
    const name = wmchName(layer, chart);
    if (!confirm(wmchT("Remove the chart “{0}” from this layer?", name))) return;
    layer.charts = layer.charts.filter(c => c !== chart);
    if (!layer.charts.length) delete layer.charts;
    if (wmch.layer === layer && String(wmch.id) === String(id)) wmchClose(false);
    wmMarkDirty();
    wmDrawSide();
    wmchSay(wmchT("Removed: {0}.", name));
  }
});

wm$("layerTool").addEventListener("change", event => {
  const t = event.target;
  // A typed field changes as it is left, before the next one has the keyboard: the panel is drawn again after it does,
  // so that what is typed next is not typed into a field that was replaced.
  if (t.tagName === "INPUT" && t.type !== "checkbox") setTimeout(() => wmchChanged(t), 0); else wmchChanged(t);
});

function wmchChanged(t) {
  const layer = wmSelectedLayer();
  if (!layer || !(t.dataset.wmchSet || t.dataset.wmchY) || !wmch.editing) return;
  const chart = wmchFind(layer, wmch.editing.id);
  if (!chart) return;
  const c = wmch.pending && wmch.pending.id === chart.id ? { ...wmch.pending.choice } : WMCH.choiceOf(chart);
  const fields = wmchInfo(layer).fields || [];
  // The control's own value becomes what its markup says, so a redraw does not carry it as an unapplied edit.
  if (t.dataset.wmchY) {
    c.y = WMCH.numberFields(fields).map(f => f.name).filter(name => (name === t.dataset.wmchY ? t.checked : c.y.includes(name)));
    if (!c.y.length) { t.checked = true; wmchSay(wmchT("A chart needs at least one number field."), true); return; }
    if (c.y.length > WMCH.MOST_SERIES) { t.checked = false; wmchSay(wmchT("A chart draws at most {0} series.", WMCH.MOST_SERIES), true); return; }
  } else {
    const set = t.dataset.wmchSet;
    const whole = (low, high, otherwise) => (t.value.trim() === "" || !Number.isFinite(Number(t.value)) ? otherwise : Math.max(low, Math.min(high, Math.round(Number(t.value)))));
    if (t.type === "checkbox") c[set] = t.checked;
    else if (set === "y0") c.y = t.value ? [t.value] : [];
    else if (set === "bins") c.bins = whole(1, 256, 32);
    else if (set === "size") c.size = whole(1, 100, 1);
    else if (set === "donut") c.donut = whole(0, 90, 0);
    else if (set === "group") c.group = Math.max(0, Math.min(50, Number(t.value) || 0));
    else if (set === "min" || set === "max") {
      c[set] = t.value.trim() === "" || !Number.isFinite(Number(t.value)) ? null : Number(t.value);
      if (c.min !== null && c.max !== null && c.min >= c.max) { wmchSay(wmchT("The axis must start below where it ends. The change was not made."), true); t.value = t.defaultValue; return; }
    } else c[set] = t.value;
    if (set === "stat" && c.stat !== "count" && !c.y.length) c.y = WMCH.numberFields(fields).slice(0, 1).map(f => f.name);
    if (set === "stat" && c.stat === "no_aggregation") c.split = "";
    if (set === "x") { if (c.split === c.x) c.split = ""; c.unit = (WMCH.isDate(WMCH.fieldOf(fields, c.x)) || (c.kind === "heat" && WMCH.isDate(WMCH.fieldOf(fields, c.second)))) && ["bar", "line", "combo", "pie", "heat"].includes(c.kind) ? c.unit || "months" : ""; if (c.unit) c.sort = "category-asc"; }
    if (set === "second" && WMCH.isDate(WMCH.fieldOf(fields, c.second))) c.unit = c.unit || "months";
    if (set === "split" && c.split) c.y = c.y.slice(0, 1);
  }
  for (const el of wm$("layerTool").querySelectorAll("[data-wmch-set], [data-wmch-y]")) {
    if (el.type === "checkbox") el.defaultChecked = el.checked;
    else if (el.tagName === "SELECT") for (const o of el.options) o.defaultSelected = o.selected;
    else el.defaultValue = el.value;
  }
  wmchWrite(layer, chart, c);
}

// ------------------------------------------------------------------------------------------------- the chart under the map

async function wmchOpen(layer, id, focus) {
  if (wmTable.layer) {
    if (!wmMayLeaveTable()) return;
    wmTable.editing = false;
    wmCloseTable();
  }
  const other = wmch.layer !== layer || String(wmch.id) !== String(id);
  wmch.layer = layer;
  wmch.id = id;
  if (other) { wmchForget(); wm$("chartBody").innerHTML = ""; }
  // On a phone the sheet would cover the chart; while it is being set up the sheet is what the reader works in.
  if (WM_PHONE.matches && focus) { wmOpenSheet(false); if (wmSide.tool) wmCloseTool(); }
  wm$("chartPanel").hidden = false;
  wm$("mapWrap").classList.add("withtable");
  wmMap.updateSize();
  if (focus) wmDrawSide();
  const loaded = wmchLoad();
  if (focus) wm$("chartTitle").focus();
  await loaded;
}

/** Closes the chart. `back` puts the keyboard on the button that opened it. */
function wmchClose(back = true) {
  if (!wmch.layer) return;
  const id = wmch.id;
  wmch.layer = null;
  wmch.id = null;
  wmch.turn++;
  wmchForget();
  wm$("chartPanel").hidden = true;
  if (!wmTable.layer) wm$("mapWrap").classList.remove("withtable");
  wmMap.updateSize();
  if (wmSide.tool === "charts") wmDrawSide();
  if (!back) return;
  // On a phone the Charts button is inside the layer's settings, so the button that opens those has the keyboard.
  const back1 = [wm$("layerTool").querySelector(`[data-focus="wmch-show-${CSS.escape(String(id))}"]`), wm$("tool-charts"), wm$("tool-properties")];
  back1.find(b => b && b.getClientRects().length)?.focus();
}

/** The layer left the map, or another map was opened: its chart goes with it. */
function wmchLayerGone(layer) {
  if (wmch.layer && (!layer || wmch.layer === layer)) wmchClose(false);
  if (!layer || (wmch.editing && wmch.editing.layer === layer.id)) wmch.editing = null;
}

function wmchForget() {
  if (wmch.picked.size) wmHighlight.getSource().clear();
  wmch.picked.clear();
  wm$("chartZoom").hidden = true;
  wm$("chartClear").hidden = true;
}

/** The map was clicked, and its marks are now what is there: the chart's picked values are let go. */
function wmchUnmark() {
  if (!wmch.layer || !wmch.picked.size) return;
  wmchForget();
  wmchMarkPicked();
  wmSayIn("chartStatus", wmchSummary(wmchFind(wmch.layer, wmch.id), wmch.data));
}

/** Reads the open chart again when what it stands on changed: the layer's filter, the time window, its features. */
function wmchRefresh(layer) {
  if (wmch.layer && (!layer || wmch.layer === layer)) { wmchForget(); wmchLoad(); }
}

const wmchSpatial = () => (wmch.byExtent ? { geometry: wmQueryBox(wmMap.getView().calculateExtent(wmMap.getSize())).join(","), geometryType: "esriGeometryEnvelope", inSR: 3857, spatialRel: "esriSpatialRelIntersects" } : {});

async function wmchLoad() {
  const { layer } = wmch;
  const chart = layer && wmchFind(layer, wmch.id);
  if (!chart) return;
  const turn = ++wmch.turn;
  const info = wmchInfo(layer);
  const spatial = { ...wmchSpatial(), ...wmTimeParam(layer) };
  wm$("chartTitle").textContent = wmchName(layer, chart);
  wmSayIn("chartStatus", "Reading…");
  try {
    const data = await WMCH.read(chart, { info, where: wmWhere(layer), named: (name, value) => wmCodedName(info, name, value),
      ask: async params => {
        if (turn !== wmch.turn) throw new Error("superseded");
        const body = wmParams({ ...params, ...spatial, f: "json" });
        // A where that names two hundred categories does not fit an address.
        return String(body).length > 1800 ? wmFetch(`${layer.url}/query`, { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: String(body) }) : wmFetch(`${layer.url}/query?${body}`);
      } });
    if (turn !== wmch.turn) return;
    wmch.data = data;
    wmchDraw();
    wmSayIn("chartStatus", wmchSummary(chart, data));
  } catch (e) {
    if (turn !== wmch.turn) return;
    wmch.data = null;
    wmch.marks = [];
    const why = wmchT("The chart could not be read: {0}", e.message || String(e));
    wm$("chartBody").innerHTML = `<div class="wmch-none"><p>${wmEscape(why)}</p><button type="button" id="chartAgain">Try again</button></div>`;
    wm$("chartAsTable").disabled = wm$("chartSave").disabled = true;
    wmSayIn("chartStatus", why, true);
  }
}

/** One line about what is drawn, and what is not. */
function wmchSummary(chart, data) {
  if (!data.kind) return wmchT("This kind of chart is not drawn here. It is kept with the map as it came.");
  if (data.need) return { category: wmchT("Choose a category field in the Charts panel."), second: wmchT("Choose a second category in the Charts panel."), number: wmchT("Choose a number field in the Charts panel.") }[data.need];
  if (data.empty) return wmch.byExtent ? wmchT("Nothing to draw: no feature in view has a value.") : wmchT("Nothing to draw: no feature of the filtered layer has a value.");
  const said = [];
  const n = wmchNumber;
  if (data.kind === "histogram") said.push(wmchT("{0} features. Mean {1}, median {2}, standard deviation {3}.", n(data.n), n(data.mean), n(data.median), n(data.dev)));
  else if (data.kind === "scatter") {
    said.push(data.total > data.points.length ? wmchT("The first {0} of {1} features are drawn.", n(data.points.length), n(data.total)) : wmchT("{0} features.", n(data.total)));
    if (WMCH.choiceOf(chart).trend && data.fit) said.push(wmchT("The trend line explains {0}% of the variation (R²).", n(Math.round(data.fit.r2 * 1000) / 10)));
  } else if (data.kind === "box") said.push(data.more ? wmchT("The first {0} boxes are drawn; there are more.", n(data.boxes.length)) : data.boxes.length === 1 ? wmchT("{0} features.", n(data.boxes[0].n)) : wmchT("{0} boxes.", n(data.boxes.length)));
  else if (data.kind === "heat") said.push(wmchT("{0} columns by {1} rows.", n(data.xs.length), n(data.ys.length)));
  else if (data.kind !== "gauge") {
    const drawn = data.categories.length;
    said.push(data.all > drawn ? wmchT("The first {0} of {1} categories are drawn.", n(drawn), n(data.all)) : drawn === 1 ? wmchT("One category.") : wmchT("{0} categories.", n(drawn)));
  }
  if (data.left) said.push(wmchT("Features not drawn because their {0} has another value: {1}.", (WMCH.fieldOf(wmchInfo(wmch.layer).fields || [], data.split) || {}).alias || data.split, n(data.left)));
  if (data.more && data.kind !== "box") said.push(wmchT("The layer holds more values than were read, so this chart is not complete."));
  return said.join(" ");
}

function wmchDraw() {
  const { data, layer } = wmch;
  const chart = layer && wmchFind(layer, wmch.id);
  const body = wm$("chartBody");
  if (!chart || !data) return;
  const ready = data.kind && !data.need && !data.empty;
  wm$("chartAsTable").disabled = !ready;
  wm$("chartSave").disabled = !ready;
  if (!ready) { body.innerHTML = `<p class="wmch-none">${wmEscape(wmchSummary(chart, data))}</p>`; wmch.marks = []; return; }
  const choice = WMCH.choiceOf(chart);
  const fields = wmchInfo(layer).fields || [];
  if (wmch.asTable) {
    const t = WMCH.table(chart, data, { category: choice.x ? ((WMCH.fieldOf(fields, choice.x) || {}).alias || choice.x) : wmchT("Category"), value: wmchT("Value"), from: wmchT("From"), to: wmchT("To"), count: wmchT("Count"), min: wmchT("Minimum"),
      q1: wmchT("First quartile"), median: wmchT("Median"), q3: wmchT("Third quartile"), max: wmchT("Maximum"), mean: wmchT("Mean"), other: wmchT("Other"), none: wmchT("No value") });
    const cell = v => (typeof v === "number" ? `<td class="num">${wmEscape(wmchNumber(v))}</td>` : `<td>${wmEscape(v)}</td>`);
    body.innerHTML = `<div class="wmch-table" tabindex="0" role="region" aria-labelledby="chartTitle"><table translate="no"><thead><tr>${t.head.map(h => `<th scope="col">${wmEscape(h)}</th>`).join("")}</tr></thead>
      <tbody>${t.rows.slice(0, 1000).map(r => `<tr>${r.map(cell).join("")}</tr>`).join("")}</tbody></table>${t.rows.length > 1000 ? `<p class="hint">${wmEscape(wmchT("The first {0} of {1} rows are shown. Save the data to have them all.", wmchNumber(1000), wmchNumber(t.rows.length)))}</p>` : ""}</div>`;
    wmch.marks = [];
    return;
  }
  const focused = body.contains(document.activeElement) ? document.activeElement.closest("[data-mark]")?.dataset.mark : null;
  const small = [choice.subtitle, choice.footer];
  const keys = choice.legend ? wmchLegend(data) : "";
  body.innerHTML = `${small[0] ? `<p class="wmch-sub" translate="no" title="${wmEscape(small[0])}">${wmEscape(small[0])}</p>` : ""}<div class="wmch-plot"><div class="wmch-svg"></div>${keys}</div>${small[1] ? `<p class="wmch-sub" translate="no" title="${wmEscape(small[1])}">${wmEscape(small[1])}</p>` : ""}`;
  const box = body.querySelector(".wmch-svg");
  const room = box.getBoundingClientRect();
  const out = WMCH.draw(chart, data, Math.max(180, room.width), Math.max(110, room.height), { number: wmchNumber, axes: wmchAxes(layer, choice), say: {
    none: wmchT("No value"), other: wmchT("Other"), bin: wmchT("{0} to {1}: {2}"), box: wmchT("{0}: median {1}, quartiles {2} and {3}, from {4} to {5}"),
    mean: wmchT("Mean {0}"), median: wmchT("Median {0}"), dev: wmchT("Standard deviation {0}") } });
  box.innerHTML = out.svg;
  wmch.marks = out.marks;
  const svg = box.firstElementChild;
  svg.setAttribute("role", "group");
  svg.setAttribute("translate", "no");
  svg.setAttribute("aria-label", wmchName(layer, chart));
  // Ten thousand points are not ten thousand buttons: a scatterplot is clicked, and read as a table.
  const pickable = data.kind !== "gauge" && data.kind !== "scatter";
  svg.querySelectorAll(".cmark").forEach((g, i) => {
    if (!pickable) { if (data.kind === "gauge") g.setAttribute("role", "img"); else g.setAttribute("aria-hidden", "true"); }
    if (data.kind === "gauge") return;
    g.classList.add("pick");
    if (!pickable) return;
    g.setAttribute("role", "button");
    g.setAttribute("aria-label", out.marks[i].label);
    g.tabIndex = i === Number(focused ?? 0) ? 0 : -1;
  });
  if (data.kind === "scatter") { svg.setAttribute("role", "img"); svg.setAttribute("aria-label", `${wmchName(layer, chart)}. ${wmchSummary(chart, data)}`); }
  wmchMarkPicked();
  if (focused !== null && focused !== undefined) svg.querySelector(`[data-mark="${focused}"]`)?.focus();
}

/** The legend, drawn only where colours tell things apart. */
function wmchLegend(data) {
  const { colour } = WMCH;
  const rows = data.kind === "pie" ? data.categories.map((c, i) => [colour(i), c.other ? c.label || wmchT("Other") : c.label ?? wmchT("No value"), wmchNumber(c.values[0])])
    : data.series && data.series.length > 1 ? data.series.map((s, i) => [s.colour || colour(i), s.name]) : null;
  if (data.kind === "heat") {
    const vs = data.cells.map(c => c.v).filter(v => v !== null);
    return vs.length ? `<div class="wmch-legend wmch-ramp" translate="no"><span>${wmEscape(wmchNumber(Math.max(...vs)))}</span><i aria-hidden="true"></i><span>${wmEscape(wmchNumber(Math.min(...vs)))}</span></div>` : "";
  }
  if (data.kind === "histogram") {
    const c = WMCH.choiceOf(wmchFind(wmch.layer, wmch.id));
    const lines = [[c.mean, 1, wmchT("Mean")], [c.median, 2, wmchT("Median")], [c.dev, 3, wmchT("Standard deviation")], [c.normal && data.dev > 0 && data.transform === "none", 4, wmchT("Normal curve")]].filter(l => l[0]);
    return lines.length ? `<ul class="wmch-legend">${lines.map(l => `<li><span class="wmch-key line" style="background:${colour(l[1])}"></span><span>${wmEscape(l[2])}</span></li>`).join("")}</ul>` : "";
  }
  return rows ? `<ul class="wmch-legend" translate="no">${rows.map(r => `<li><span class="wmch-key" style="background:${wmEscape(r[0])}"></span><span>${wmEscape(r[1])}</span>${r[2] === undefined ? "" : `<b>${wmEscape(r[2])}</b>`}</li>`).join("")}</ul>` : "";
}

function wmchMarkPicked() {
  const any = wmch.picked.size > 0;
  for (const g of wm$("chartBody").querySelectorAll(".cmark")) {
    const on = wmch.picked.has(Number(g.dataset.mark));
    g.classList.toggle("dim", any && !on);
    if (g.getAttribute("role") === "button") g.setAttribute("aria-pressed", String(on));
  }
  wm$("chartZoom").hidden = !any;
  wm$("chartClear").hidden = !any;
}

/** Shows the picked values' features on the map. */
async function wmchPick(index, more) {
  // Alone, a value is picked, or let go when it was the only one; with Ctrl or Shift it joins the others or leaves them.
  const had = wmch.picked.has(index), only = had && wmch.picked.size === 1;
  if (!more) wmch.picked.clear();
  if (more ? had : only) wmch.picked.delete(index); else wmch.picked.add(index);
  wmchMarkPicked();
  wmHighlight.getSource().clear();
  const { layer } = wmch;
  if (!wmch.picked.size) { wmSayIn("chartStatus", wmchSummary(wmchFind(layer, wmch.id), wmch.data)); return; }
  const turn = wmch.turn, asked = wmch.asked = (wmch.asked || 0) + 1;
  const chart = wmchFind(layer, wmch.id);
  const own = chart.dataFilters && typeof chart.dataFilters === "object" ? chart.dataFilters.where : "";
  const where = WMCH.and(wmWhere(layer), own, [...wmch.picked].map(i => `(${wmch.marks[i].where || "1=1"})`).join(" OR "));
  try {
    const params = { where, ...wmchSpatial(), ...wmTimeParam(layer) };
    const post = p => wmFetch(`${layer.url}/query`, { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: String(wmParams({ ...p, f: "json" })) });
    const [counted, got] = await Promise.all([post({ ...params, returnCountOnly: true }), post({ ...params, outFields: wmchOid(wmchInfo(layer)), returnGeometry: true, outSR: 3857, resultRecordCount: WMCH_SHOWN })]);
    if (turn !== wmch.turn || asked !== wmch.asked) return;
    const features = WM_ESRI.readFeatures(got, { featureProjection: WM_MERCATOR });
    wmHighlight.getSource().addFeatures(features);
    const total = Number(counted && counted.count) || features.length;
    const label = wmch.picked.size === 1 ? wmch.marks[[...wmch.picked][0]].label : wmchT("{0} values", wmch.picked.size);
    wmSayIn("chartStatus", total > features.length ? wmchT("{0}. The first {1} of {2} features are marked on the map.", label, wmchNumber(features.length), wmchNumber(total))
      : total === 1 ? wmchT("{0}. One feature is marked on the map.", label) : wmchT("{0}. {1} features are marked on the map.", label, wmchNumber(total)));
  } catch (e) {
    if (asked === wmch.asked) wmSayIn("chartStatus", wmchT("The features could not be read: {0}", e.message || String(e)), true);
  }
}

wm$("chartBody").addEventListener("click", event => {
  if (event.target.closest("#chartAgain")) { wm$("chartTitle").focus(); wmchLoad(); return; }
  const mark = event.target.closest(".cmark.pick");
  if (!mark) return;
  if (mark.tabIndex >= 0 || mark.getAttribute("role") === "button") wmchRove(mark);
  wmchPick(Number(mark.dataset.mark), event.ctrlKey || event.metaKey || event.shiftKey);
});

function wmchRove(mark) {
  for (const g of wm$("chartBody").querySelectorAll('.cmark[tabindex="0"]')) g.tabIndex = -1;
  mark.tabIndex = 0;
  mark.focus();
}

wm$("chartBody").addEventListener("keydown", event => {
  const mark = event.target.closest('.cmark[role="button"]');
  if (!mark) return;
  if (event.key === "Enter" || event.key === " ") { event.preventDefault(); wmchPick(Number(mark.dataset.mark), event.ctrlKey || event.metaKey || event.shiftKey); return; }
  const all = [...wm$("chartBody").querySelectorAll('.cmark[role="button"]')], at = all.indexOf(mark);
  const next = { ArrowRight: at + 1, ArrowDown: at + 1, ArrowLeft: at - 1, ArrowUp: at - 1, Home: 0, End: all.length - 1 }[event.key];
  if (next === undefined) return;
  event.preventDefault();
  if (all[next]) wmchRove(all[next]);
});

wm$("chartPanel").addEventListener("keydown", event => {
  if (event.key !== "Escape") return;
  event.preventDefault();
  if (wmch.picked.size) { wmchForget(); wmchMarkPicked(); wmSayIn("chartStatus", wmchSummary(wmchFind(wmch.layer, wmch.id), wmch.data)); } else wmchClose();
});

wm$("chartClose").addEventListener("click", () => wmchClose());
wm$("chartClear").addEventListener("click", () => {
  wmchForget();
  wmchMarkPicked();
  wmSayIn("chartStatus", wmchSummary(wmchFind(wmch.layer, wmch.id), wmch.data));
  (wm$("chartBody").querySelector('.cmark[tabindex="0"]') || wm$("chartTitle")).focus();
});
wm$("chartZoom").addEventListener("click", () => {
  const extent = wmHighlight.getSource().getExtent();
  if (!wmHighlight.getSource().getFeatures().length || !extent.every(Number.isFinite)) return;
  wmch.selfMove = true;
  wmFit(extent);
});
wm$("chartByExtent").addEventListener("change", event => { wmch.byExtent = event.target.checked; wmchRefresh(); });
wm$("chartAsTable").addEventListener("click", () => {
  wmch.asTable = !wmch.asTable;
  wm$("chartAsTable").setAttribute("aria-pressed", String(wmch.asTable));
  wmchForget();
  wmchDraw();
});

/** The chart's numbers as a CSV file, every row of them. */
wm$("chartSave").addEventListener("click", () => {
  const chart = wmch.layer && wmchFind(wmch.layer, wmch.id);
  if (!chart || !wmch.data) return;
  const t = WMCH.table(chart, wmch.data, { none: "" });
  // A cell a spreadsheet would read as a formula is written as text.
  const cell = v => { const s = typeof v === "string" && /^[=+\-@\t\r]/.test(v) ? `'${v}` : String(v ?? ""); return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; };
  const url = URL.createObjectURL(new Blob([`\ufeff${[t.head, ...t.rows].map(r => r.map(cell).join(",")).join("\r\n")}\r\n`], { type: "text/csv" }));
  const a = document.createElement("a");
  a.href = url;
  a.download = `${wmchName(wmch.layer, chart).replace(/[\\/:*?"<>|]+/g, " ").trim() || "chart"}.csv`;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 10000);
  wmSayIn("chartStatus", wmchT("Saved: {0}", a.download));
});

wmMap.on("moveend", () => {
  if (wmch.selfMove) { wmch.selfMove = false; return; }
  if (wmch.layer && wmch.byExtent) wmchRefresh();
});

new ResizeObserver(() => {
  const r = wm$("chartBody").getBoundingClientRect();
  const size = `${Math.round(r.width)}x${Math.round(r.height)}`;
  if (!wmch.layer || size === wmch.sized || r.width < 40) return;
  wmch.sized = size;
  if (wmch.data && !wmch.asTable) wmchDraw();
}).observe(wm$("chartBody"));
