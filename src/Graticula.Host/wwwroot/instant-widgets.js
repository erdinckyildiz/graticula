/*
  Instant Apps' own widgets — ADR-384 §5.7. What an app shows that ArcGIS's experiences have no widget for, drawn in the
  experience runtime's page beside its widgets: filters an author wrote, the chosen feature in a panel, a slider through
  a field's numbers, a legend that filters, a countdown, the map's own charts, attachments, inset maps, maps that move
  together, slides over the map and a set of items; and the cover, the welcome and the names under the pointer.
  instant-core.js says what they hold; experience.js lends them its map and its language.

  One global, GraticulaInstantWidgets.
*/
(function () {
  "use strict";

  const I = window.GraticulaInstant;

  function install(DRAW, kit) {
    const { state, h, t, heard, whenMap, conditions } = kit;
    const Dash = window.GraticulaDashboardPage, D = window.GraticulaDashboard, Charts = window.GraticulaCharts;
    const PC = window.GraticulaPopupCard, SYM = window.GraticulaEsriSymbols;
    const calm = () => window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    const lang = () => document.documentElement.lang || undefined;
    const number = (v, digits = 2) => (Number.isFinite(Number(v)) && v !== null && v !== "" ? Number(v).toLocaleString(lang(), { maximumFractionDigits: digits }) : String(v ?? ""));

    /** An element: `tag.class`, its attributes, and children as nodes or text. */
    function el(name, attrs = {}, ...kids) {
      const [tag, ...classes] = name.split(".");
      const e = document.createElement(tag || "div");
      if (classes.length) e.className = classes.join(" ");
      for (const [k, v] of Object.entries(attrs || {})) {
        if (v === undefined || v === null || v === false) continue;
        if (k.startsWith("on")) e.addEventListener(k.slice(2), v); else e.setAttribute(k, v === true ? "" : v);
      }
      e.append(...kids.flat(Infinity).filter(k => k !== null && k !== undefined && k !== false));
      return e;
    }
    /** Children put in a box, those that are nothing left out: `append` itself writes "null". */
    const add = (box, ...kids) => box.append(...kids.flat(Infinity).filter(k => k !== null && k !== undefined && k !== false));
    /** Words a person wrote or a layer holds: left as they are by the page's translation, in their own direction. */
    const theirs = (name, words, attrs = {}) => { const e = el(name, { translate: "no", dir: "auto", ...attrs }); e.textContent = words; return e; };
    /** What a reader chose, by the kind of widget, kept while the page is laid again at another size. */
    const kept = (kind, make) => { const m = state.instantKept || (state.instantKept = new Map()); if (!m.has(kind)) m.set(kind, make()); return m.get(kind); };
    /** One run at a time; what is asked while one runs is run after it, the last of them only. */
    const latest = fn => { let on = false, again = null; return async (...a) => { if (on) { again = a; return; } on = true; try { await fn(...a); while (again) { const b = again; again = null; await fn(...b); } } finally { on = false; } }; };
    const mapOf = async (w, i = 0) => { const id = (w.useMapWidgetIds || [])[i]; return id && await whenMap(id) ? Dash.state.maps.get(id) : null; };
    /** A widget's own condition on the map's layers (`op id → SQL`), kept beside the others' and asked with them. */
    const condition = (ctx, key, where) => { conditions().set(key, { mapId: ctx.widget.id, where }); return ctx.refilter(); };
    const baseOf = held => (held.op.layerDefinition || {}).definitionExpression || "1=1";
    const nameOf = held => held.op.title || (held.info && held.info.name) || "";
    const oidOf = held => (held.info && held.info.objectIdField) || "OBJECTID";
    const fieldOf = (held, name) => ((held.info && held.info.fields) || []).find(f => String(f.name).toLowerCase() === String(name).toLowerCase()) || null;
    const query = (held, params) => Dash.api(`${held.url}/query`, { f: "json", where: baseOf(held), ...params });
    const featured = ctx => [...ctx.layers.values()].filter(l => l.source && l.info);
    const heldBy = (ctx, id) => [...ctx.layers.values()].find(l => String(l.op.id) === String(id)) || null;
    const ESRI = new ol.format.EsriJSON();
    /** A query's answer as features on the map's projection. */
    const read = body => ESRI.readFeatures(body, { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" });
    const attributesOf = f => { const a = { ...f.getProperties() }; delete a.geometry; return a; };
    /** What a feature is called: its pop-up's title, its layer's display field, or its number. */
    function titleOf(held, f) {
      const attributes = attributesOf(f), popup = held.op.popupInfo;
      const said = PC && popup ? D.stripTags(PC.titleText(popup, { attributes, info: held.info }) || "").trim() : "";
      if (said) return said;
      const by = held.info && held.info.displayField;
      const v = by ? Dash.displayValue(held.info, by, attributes[by]) : "";
      return v || `${nameOf(held)} ${attributes[oidOf(held)] ?? ""}`.trim();
    }
    /** The map moved to a feature, which opens its pop-up there. */
    function show(ctx, held, f, { popup = true } = {}) {
      const g = f.getGeometry();
      if (g) {
        const extent = g.getExtent(), view = ctx.map.getView();
        if (ol.extent.getWidth(extent) > 0 || ol.extent.getHeight(extent) > 0) view.fit(extent, { padding: [60, 60, 60, 60], maxZoom: 17, duration: calm() ? 0 : 400 });
        else view.animate({ center: ol.extent.getCenter(extent), zoom: Math.max(view.getZoom() || 0, 13), duration: calm() ? 0 : 400 });
      }
      if (popup) ctx.popup([{ f, layer: held.layer }], { focus: false });
      else if (g) ctx.flash([ESRI.writeGeometryObject(g, { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" })]);
    }
    /** A widget that follows its map: it says it waits, and says why where nothing can be drawn. */
    function follow(kind, make) {
      DRAW[`graticula/${kind}`] = (w, frame) => {
        const box = el(`div.giBox.gi-${kind}`, { role: "group", "aria-label": D.stripTags(w.label || "") || t("Tools") });
        const wait = el("p.giHint", { role: "status" }, "Loading the map…");
        add(box, wait);
        add(frame, box);
        if (state.designing) { wait.textContent = "This part works when the app is open."; return; }
        mapOf(w).then(ctx => {
          if (!ctx) { wait.textContent = "The map could not be shown."; return null; }
          wait.remove();
          return make(w, box, ctx, frame);
        }).catch(e => { box.replaceChildren(el("p.giHint", { role: "status" }, t("Could not be drawn: {0}", String((e && e.message) || e)))); });
      };
    }
    const pressed = (b, on) => { b.setAttribute("aria-pressed", String(on)); };
    /** A button that is off for now, but keeps the focus it has. */
    const off = (b, is) => { if (is) b.setAttribute("aria-disabled", "true"); else b.removeAttribute("aria-disabled"); };
    const act = (b, fn) => b.addEventListener("click", () => { if (b.getAttribute("aria-disabled") !== "true") fn(); });
    const button = (words, fn, cls = "button.giButton") => { const b = el(cls, { type: "button" }, words); act(b, fn); return b; };

    // ----------------------------------------------------------------------------------------------------- filters

    /** What the filters start with: the conditions their author left on. */
    const answersOf = config => kept("filter", () => Object.fromEntries(I.filtersOf(config).flatMap(l => l.expressions.filter(e => e.where && !e.field && e.active).map(e => [e.key, true]))));
    function filterWheres(config, answers) {
      const where = new Map();
      for (const l of I.filtersOf(config)) { const w = I.filterWhere(l, answers); if (w) where.set(l.id, w); }
      return where;
    }
    follow("filter", async (w, box, ctx) => {
      const config = (w.config || {}).filters, layers = I.filtersOf(config).filter(l => heldBy(ctx, l.id));
      if (!layers.length) { add(box, el("p.giHint", {}, "No filters are set for this map.")); return; }
      const answers = answersOf(config), says = el("p.giHint", { role: "status" });
      const apply = latest(async () => {
        const where = filterWheres(config, answers);
        await condition(ctx, "filter", where);
        const shown = layers.map(l => heldBy(ctx, l.id)).filter(l => l && l.source).reduce((n, l) => n + l.source.getFeatures().length, 0);
        says.textContent = where.size ? (shown === 1 ? t("1 feature is shown.") : t("{0} features are shown.", number(shown))) : t("Everything is shown.");
        off(clear, !Object.keys(answers).length);
      });
      const clear = button("Clear the filters", () => { for (const k of Object.keys(answers)) delete answers[k]; draw(); apply(); });
      const parts = el("div.giStack");
      const draw = () => { parts.replaceChildren(...layers.map(layer)); };
      const layer = l => {
        const held = heldBy(ctx, l.id);
        return el("fieldset.giSet", {}, theirs("legend", l.title || nameOf(held)), l.expressions.map(e => expression(held, e)));
      };
      const expression = (held, e) => {
        const f = e.field ? fieldOf(held, e.field) : null, name = e.name || (f && (f.alias || f.name)) || e.field;
        if (e.where && !e.field) {
          const input = el("input", { type: "checkbox" });
          input.checked = answers[e.key] === true;
          input.addEventListener("change", () => { if (input.checked) answers[e.key] = true; else delete answers[e.key]; apply(); });
          return el("label.giCheck", {}, input, theirs("span", e.name || e.where));
        }
        if (e.type === "number" || e.type === "range" || e.type === "date") {
          const kind = e.type === "date" ? "date" : "number", now = answers[e.key] || {};
          const end = (k, words, hint) => {
            const input = el("input", { type: kind, step: kind === "number" ? "any" : null, placeholder: kind === "number" && hint !== undefined && hint !== null ? String(hint) : null });
            input.value = now[k] || "";
            input.addEventListener("change", () => {
              const next = { ...(answers[e.key] || {}), [k]: input.value };
              if (!next.from && !next.to) delete answers[e.key]; else answers[e.key] = next;
              apply();
            });
            return el("label.giEnd", {}, el("span", {}, words), input);
          };
          return el("fieldset.giRange", {}, theirs("legend", name), end("from", "From", e.min), end("to", "To", e.max));
        }
        // A field's own values, to choose any number of.
        const set = el("fieldset.giValues", {}, theirs("legend", name)), wait = el("p.giHint", {}, "Reading its values…");
        add(set, wait);
        query(held, { outFields: e.field, returnDistinctValues: "true", returnGeometry: "false", orderByFields: e.field, resultRecordCount: "200" }).then(body => {
          const key = (body.features || [])[0] ? Object.keys(body.features[0].attributes).find(k => k.toLowerCase() === e.field.toLowerCase()) : "";
          const values = (body.features || []).map(x => x.attributes[key]).filter(v => v !== null && v !== undefined && v !== "");
          wait.remove();
          if (!values.length) { add(set, el("p.giHint", {}, "It has no values.")); return; }
          const list = el("div.giChecks");
          for (const v of values) {
            const input = el("input", { type: "checkbox" });
            input.checked = Array.isArray(answers[e.key]) && answers[e.key].includes(v);
            input.addEventListener("change", () => {
              const had = Array.isArray(answers[e.key]) ? answers[e.key].filter(x => x !== v) : [];
              if (input.checked) had.push(v);
              if (had.length) answers[e.key] = had; else delete answers[e.key];
              apply();
            });
            add(list, el("label.giCheck", {}, input, theirs("span", Dash.displayValue(held.info, e.field, v))));
          }
          add(set, list);
          if (body.exceededTransferLimit) add(set, el("p.giHint", {}, "Only the first 200 values are listed."));
        }).catch(() => { wait.textContent = "Its values could not be read."; });
        return set;
      };
      draw();
      add(box, el("div.giTop", {}, says, clear), parts);
      await apply();
    });

    // ------------------------------------------------------------------------------------- the feature that is chosen

    /** The map's pop-up put in the panel instead of over the map, and the panel brought forward for it. */
    follow("feature", async (w, box, ctx, frame) => {
      const hint = el("p.giHint", {}, "Choose a feature on the map to read about it here.");
      add(box, hint);
      const over = ctx.popup;
      ctx.popup = (found, opts = {}) => {
        const made = over(found, { ...opts, focus: false });
        if (!made) return false;
        const card = ctx.map.getTargetElement().querySelector(".dbPopup");
        if (!card || !box.isConnected) return made;
        box.querySelector(".dbPopup")?.remove();
        card.setAttribute("role", "group");
        add(box, card);
        hint.hidden = true;
        card.querySelector(".close").addEventListener("click", () => { hint.hidden = false; });
        const pane = frame.closest(".xbPane");
        if (pane && pane.hidden) pane.parentElement.querySelector(":scope > .xbToggle")?.click();
        const panel = frame.closest('[role="tabpanel"]');
        if (panel && panel.hidden) document.getElementById(panel.getAttribute("aria-labelledby"))?.click();
        heard(t("The panel shows {0}.", `\u2068${card.getAttribute("aria-label") || ""}\u2069`));
        return made;
      };
    });

    // ------------------------------------------------------------------------------------ a slider through a field

    follow("number-slider", async (w, box, ctx) => {
      const sliders = ((w.config || {}).sliders || []).filter(s => heldBy(ctx, s.layerId));
      if (!sliders.length) { add(box, el("p.giHint", {}, "No field is chosen for the slider yet.")); return; }
      const now = kept("number-slider", () => ({})), playing = new Map();
      const apply = latest(async () => {
        const where = new Map();
        for (const s of sliders) {
          const sql = now[s.id] === undefined ? "" : I.sliderWhere(s, now[s.id]);
          if (sql) where.set(String(s.layerId), where.has(String(s.layerId)) ? `(${where.get(String(s.layerId))}) AND (${sql})` : sql);
        }
        await condition(ctx, "number-slider", where);
      });
      for (const s of sliders) {
        const held = heldBy(ctx, s.layerId), f = fieldOf(held, s.field);
        if (!Number.isFinite(s.min) || !Number.isFinite(s.max) || !(s.max > s.min)) {
          const answer = await query(held, { returnGeometry: "false", outStatistics: JSON.stringify([["min", "lo"], ["max", "hi"]].map(([statisticType, outStatisticFieldName]) => ({ statisticType, onStatisticField: s.field, outStatisticFieldName }))) }).catch(() => null);
          const a = answer && answer.features && answer.features[0] && answer.features[0].attributes || {};
          const get = k => Number(a[Object.keys(a).find(x => x.toLowerCase() === k)]);
          if (!Number.isFinite(s.min)) s.min = get("lo");
          if (!Number.isFinite(s.max) || !(s.max > s.min)) s.max = get("hi");
        }
        const name = s.title || (f ? I.fieldLabel(f, held && held.op.popupInfo) : s.field);
        if (!(s.max > s.min)) { add(box, el("p.giHint", {}, t("{0} has no range of numbers to move through.", name))); continue; }
        const whole = f && /Integer|OID/.test(f.type || "") && Number.isInteger(s.min) && Number.isInteger(s.max);
        const step = s.steps > 0 ? (s.max - s.min) / s.steps : whole ? Math.max(1, Math.round((s.max - s.min) / 100)) : (s.max - s.min) / 100;
        s.steps = s.steps || Math.round((s.max - s.min) / step);
        if (now[s.id] === undefined) now[s.id] = Number.isFinite(s.start) ? s.start : s.mode === "cumulative-from-end" ? s.min : s.max;
        const id = `gi-sl-${String(s.id).replace(/[^\w-]/g, "_")}`;
        // The page's numbers; a year written as a year, by its name or because every value is one.
        const years = whole && (D.isYearField({ ...(f || {}), name: s.field }) || (s.min >= 1500 && s.max <= 2100));
        const said = v => `${years ? String(Math.round(v)) : number(v)}${s.unit}`;
        const range = el("input", { type: "range", id, min: String(s.min), max: String(s.max), step: String(step), value: String(now[s.id]) }), out = theirs("output", "", { for: id });
        const tell = () => {
          const v = Number(range.value);
          out.textContent = s.mode === "instant" ? said(v) : s.mode === "cumulative-from-end" ? t("{0} and above", said(v)) : t("Up to {0}", said(v));
          range.setAttribute("aria-valuetext", out.textContent);
        };
        if (s.mode !== "instant") out.removeAttribute("translate");
        const to = v => { now[s.id] = v; range.value = String(v); tell(); apply(); };
        const stop = () => { clearInterval(playing.get(s.id)); playing.delete(s.id); play.textContent = t("Play"); };
        const go = () => {
          if (Number(range.value) >= s.max) to(s.min);
          play.textContent = t("Pause");
          playing.set(s.id, setInterval(() => {
            if (!box.isConnected) { stop(); return; }
            if (Number(range.value) >= s.max) { if (s.loop) to(s.min); else stop(); return; }
            to(Math.min(s.max, Number(range.value) + step));
          }, Math.max(400, s.seconds * 1000)));
        };
        const play = button("Play", () => (playing.has(s.id) ? stop() : go()));
        range.addEventListener("input", () => { if (playing.has(s.id)) stop(); to(Number(range.value)); });
        const label = theirs("label", name, { for: id });
        add(box, el("div.giSlider", {}, el("div.giRow", {}, label, out), el("div.giRow", {}, play, range), el("div.giEnds", { "aria-hidden": "true" })));
        box.lastElementChild.querySelector(".giEnds").append(el("span", {}, said(s.min)), el("span", {}, said(s.max)));
        tell();
        if (s.play && !calm()) go();
      }
      await apply();
    });

    // ------------------------------------------------------------------------------------------ a legend that filters

    follow("interactive-legend", async (w, box, ctx) => {
      const c = w.config || {}, named = new Set((c.layers || []).map(String));
      const rows = held => I.classesOf(((held.op.layerDefinition && held.op.layerDefinition.drawingInfo) || (held.info && held.info.drawingInfo) || {}).renderer);
      const layers = featured(ctx).filter(l => (!named.size || named.has(String(l.op.id))) && rows(l).length > 1);
      if (!layers.length) { add(box, el("p.giHint", {}, "No layer of this map is drawn in classes, so there is nothing to choose from.")); return; }
      const chosen = kept("interactive-legend", () => ({})), says = el("p.giHint", { role: "status" });
      const apply = latest(async () => {
        const where = new Map();
        for (const l of layers) {
          const on = rows(l).filter(r => (chosen[l.op.id] || []).includes(r.key));
          if (on.length) where.set(String(l.op.id), `(${on.map(r => r.where).join(" OR ")})`);
        }
        await condition(ctx, "interactive-legend", where);
        off(clear, !where.size);
        const n = layers.reduce((x, l) => x + l.source.getFeatures().length, 0);
        says.textContent = where.size ? (n === 1 ? t("1 feature is shown.") : t("{0} features are shown.", number(n))) : t("Everything is shown.");
      });
      const clear = button("Show everything", () => { for (const k of Object.keys(chosen)) delete chosen[k]; for (const b of box.querySelectorAll("[aria-pressed]")) pressed(b, false); apply(); });
      add(box, el("div.giTop", {}, says, clear), el("p.giHint", {}, "Choose classes to show only them."));
      for (const l of layers) {
        const list = el("ul.giClasses");
        for (const r of rows(l)) {
          const swatch = el("span.giSwatch", { "aria-hidden": "true" });
          swatch.innerHTML = SYM.swatchHtml(r.symbol, "#7a869a");
          const label = r.other ? el("span", {}, "Other") : theirs("span", r.label);
          const b = el("button.giClass", { type: "button" }, swatch, label);
          pressed(b, (chosen[l.op.id] || []).includes(r.key));
          b.addEventListener("click", () => {
            const had = (chosen[l.op.id] || []).filter(k => k !== r.key), on = b.getAttribute("aria-pressed") !== "true";
            if (on) had.push(r.key);
            chosen[l.op.id] = had;
            pressed(b, on);
            apply();
          });
          add(list, el("li", {}, b));
          if (c.count) query(l, { where: `(${baseOf(l)}) AND ${r.where}`, returnCountOnly: "true" }).then(x => { if (Number.isFinite(x.count)) add(b, theirs("span.giCount", number(x.count))); }).catch(() => {});
        }
        add(box, theirs("h3", nameOf(l)), list);
      }
      await apply();
    });

    // ---------------------------------------------------------------------------------------------- one after another

    /** Previous and Next with where the reader is, for whatever is read one at a time. */
    function pager(count, go, words) {
      const at = el("span.giAt", { "aria-live": "polite" });
      const back = button("Previous", () => go(-1)), on = button("Next", () => go(1));
      return { bar: el("div.giPager", {}, back, at, on), set(i, loop = false, name = "") { at.textContent = t(words || "{0} of {1}", number(i + 1), number(count())); if (name) add(at, " ", theirs("span.xbSr", name)); off(back, !loop && i <= 0); off(on, !loop && i >= count() - 1); } };
    }

    follow("countdown", async (w, box, ctx) => {
      const c = w.config || {}, held = heldBy(ctx, c.layerId), f = held && fieldOf(held, c.field);
      if (!held || !f) { add(box, el("p.giHint", {}, c.layerId && c.field ? (kit.state.me && kit.state.me.authenticated ? "This list cannot be shown: its layer is not shared with you." : "This list cannot be shown: its layer is not shared with everyone.") : "No layer and field are chosen to order by yet.")); return; }
      const body = await query(held, { where: `(${baseOf(held)}) AND ${f.name} IS NOT NULL`, outFields: "*", returnGeometry: "true", outSR: "4326", orderByFields: `${f.name} ${c.descending ? "DESC" : "ASC"}`, resultRecordCount: String(c.number) });
      const feats = read(body);
      if (!feats.length) { add(box, el("p.giHint", {}, "The layer has nothing to put in order.")); return; }
      const order = feats.map((x, i) => ({ f: x, rank: i + 1 }));
      if (c.down) order.reverse();
      let at = 0;
      // As its pop-up writes it: the label and the number format its author gave the field.
      const popup = held.op.popupInfo, asked = ((popup && popup.fieldInfos) || []).find(i => i && String(i.fieldName).toLowerCase() === f.name.toLowerCase());
      const shown = v => (typeof v === "number" && PC && !(f.domain && f.domain.type === "codedValue") && !/Date|Timestamp/.test(f.type || "") ? PC.formatValue(v, asked && asked.format, f.type) : Dash.displayValue(held.info, f.name, v));
      const list = el("ol.giOrder"), p = pager(() => order.length, d => choose(at + d));
      const choose = (i, quiet = false) => {
        at = Math.max(0, Math.min(order.length - 1, i));
        [...list.children].forEach((li, k) => { const b = li.firstElementChild; if (k === at) b.setAttribute("aria-current", "true"); else b.removeAttribute("aria-current"); });
        const here = list.children[at];
        if (list.scrollHeight <= list.clientHeight + 1) { if (!quiet) here.scrollIntoView({ block: "nearest" }); }
        else if (here.offsetTop < list.scrollTop || here.offsetTop + here.offsetHeight > list.scrollTop + list.clientHeight) list.scrollTop = here.offsetTop - list.offsetTop;
        p.set(at, false, quiet ? "" : titleOf(held, order[at].f));
        if (!quiet) show(ctx, held, order[at].f);
      };
      order.forEach((x, i) => {
        const b = el("button.giRank", { type: "button" }, theirs("span.giNo", number(x.rank)), el("span", {}, theirs("b", titleOf(held, x.f)), theirs("span.giHint", `${I.fieldLabel(f, popup)}: ${shown(x.f.get(f.name))}`)));
        b.addEventListener("click", () => choose(i));
        add(list, el("li", {}, b));
      });
      add(box, p.bar, list);
      choose(0, true);
    });

    // ------------------------------------------------------------------------------------------- the map's own charts

    follow("charts", async (w, box, ctx) => {
      const wanted = ((w.config || {}).charts || []).map(String), all = [];
      for (const l of featured(ctx)) for (const chart of (Array.isArray(l.op.charts) ? l.op.charts : [])) if (Charts.kindOf(chart)) all.push({ l, chart, key: `${l.op.id}|${chart.id}` });
      const some = wanted.length ? wanted.map(k => all.find(x => x.key === k || String(x.chart.id) === k)).filter(Boolean) : all;
      if (!some.length) { add(box, el("p.giHint", {}, "This map has no charts. Make one in the map viewer: a layer's Charts.")); return; }
      const says = el("p.giHint", { role: "status" });
      let chosen = null;
      const clear = button("Show everything", () => choose(null));
      off(clear, true);
      const choose = latest(async next => {
        chosen = chosen && next && chosen.key === next.key && chosen.i === next.i ? null : next;
        for (const g of box.querySelectorAll(".cmark.pick")) { const on = !!chosen && g.dataset.chart === chosen.key && Number(g.dataset.mark) === chosen.i; g.setAttribute("aria-pressed", String(on)); g.classList.toggle("on", on); }
        await condition(ctx, "charts", chosen ? new Map([[String(chosen.l.op.id), chosen.where]]) : new Map());
        off(clear, !chosen);
        says.textContent = chosen ? t("The map shows only {0}.", `\u2068${chosen.label}\u2069`) : t("Everything is shown.");
      });
      add(box, el("div.giRow", {}, says, clear));
      says.textContent = t("Choose a part of a chart to show only it on the map.");
      for (const { l, chart, key } of some) {
        const choice = Charts.choiceOf(chart), title = choice.title || nameOf(l);
        const plot = el("div.giPlot", {}, el("p.giHint", {}, "Reading…"));
        const fig = el("figure.giChart", {}, theirs("figcaption", title), plot);
        add(box, fig);
        (async () => {
          const coded = (n, v) => Dash.displayValue(l.info, n, v) || v;
          const data = await Charts.read(chart, { info: l.info, where: baseOf(l), named: coded, ask: params => Dash.api(`${l.url}/query`, { ...params, f: "json" }) });
          if (data.empty || data.need || !data.kind) { plot.replaceChildren(el("p.giHint", {}, "This chart has no values.")); return; }
          const draw = () => {
            const width = plot.clientWidth;
            if (width < 60) return;
            const had = document.activeElement && plot.contains(document.activeElement) ? document.activeElement.dataset.mark : null;
            const out = Charts.draw(chart, data, width, Math.min(340, Math.max(200, width * 0.66)), { number: v => number(v), say: { none: t("No value"), other: t("Other") } });
            plot.innerHTML = out.svg;
            const svg = plot.firstElementChild;
            svg.setAttribute("role", "group");
            svg.setAttribute("translate", "no");
            svg.setAttribute("aria-label", title);
            const pick = data.kind !== "gauge" && data.kind !== "scatter";
            svg.querySelectorAll(".cmark").forEach((g, i) => {
              const m = out.marks[i];
              if (!pick || !m || !m.where) { g.setAttribute("aria-hidden", "true"); return; }
              g.classList.add("pick");
              Object.assign(g.dataset, { chart: key });
              const on = !!chosen && chosen.key === key && chosen.i === i;
              g.classList.toggle("on", on);
              for (const [k, v] of Object.entries({ role: "button", tabindex: "0", "aria-label": m.label, "aria-pressed": String(on) })) g.setAttribute(k, v);
              const take = () => choose({ key, i, l, where: m.where, label: m.label });
              g.addEventListener("click", take);
              g.addEventListener("keydown", e => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); take(); } });
              if (had !== null && String(i) === had) g.focus({ preventScroll: true });
            });
          };
          new ResizeObserver(draw).observe(plot);
          draw();
          if (data.series && data.series.length > 1) add(fig, el("ul.giKeys", {}, data.series.map((s, i) => { const li = theirs("li", s.name); li.prepend(el("i", { style: `background:${s.colour || Charts.colour(i)}`, "aria-hidden": "true" })); return li; })));
          const tab = Charts.table(chart, data, { category: t("Category"), value: t("Value"), other: t("Other") });
          add(fig, el("details", {}, el("summary", {}, "As a table"), el("div.giTable", {}, el("table", {}, el("thead", {}, el("tr", {}, tab.head.map(x => theirs("th", String(x ?? ""), { scope: "col" })))),
            el("tbody", {}, tab.rows.map(r => el("tr", {}, r.map((x, i) => (i ? theirs("td", number(x)) : theirs("th", String(x ?? ""), { scope: "row" }))))))))));
        })().catch(e => { plot.replaceChildren(el("p.giHint", {}, t("This chart could not be read: {0}", e.message || ""))); });
      }
    });

    // ------------------------------------------------------------------------------------------------- attachments

    follow("attachments", async (w, box, ctx) => {
      const c = w.config || {}, named = c.layerId && heldBy(ctx, c.layerId), could = (named ? [named] : featured(ctx)).filter(l => l.info && l.info.hasAttachments);
      if (!could.length) { add(box, el("p.giHint", {}, "No layer of this map has attachments.")); return; }
      // The layer chosen, or the first that has something attached to it.
      let held = could[0], groups = [];
      for (const l of could) {
        const answer = await Dash.api(`${l.url}/queryAttachments`, { f: "json", definitionExpression: baseOf(l), returnUrl: "true" });
        groups = (answer.attachmentGroups || []).filter(g => (g.attachmentInfos || []).length);
        if (groups.length) { held = l; break; }
      }
      const oid = oidOf(held);
      if (!groups.length) { add(box, el("p.giHint", {}, "Nothing is attached to the features of this map yet.")); return; }
      const files = new Map(), p = pager(() => groups.length, d => choose(at + d), "Feature {0} of {1}"), stage = el("div.giStack", { "aria-live": "off" });
      let at = 0, turn = 0;
      const choose = async (i, quiet = false) => {
        at = Math.max(0, Math.min(groups.length - 1, i));
        p.set(at);
        const me = ++turn, g = groups[at];
        const body = await Dash.api(`${held.url}/query`, { f: "json", objectIds: String(g.parentObjectId), outFields: "*", returnGeometry: "true", outSR: "4326" });
        if (me !== turn) return;
        const f = read(body)[0], title = f ? titleOf(held, f) : `${oid} ${g.parentObjectId}`;
        const pics = [];
        for (const a of g.attachmentInfos) {
          const url = `${held.url}/${g.parentObjectId}/attachments/${a.id}`;
          if (/^image\//i.test(a.contentType || "")) {
            const img = el("img", { alt: a.name || "" });
            pics.push(el("figure.giPic", {}, img, theirs("figcaption", a.name || "")));
            Dash.fileUrl(url, files).then(u => { if (u) img.src = u; else img.replaceWith(el("p.giHint", {}, "It could not be read.")); });
          } else {
            const b = el("button.giButton", { type: "button" }, theirs("span", a.name || String(a.id)));
            b.addEventListener("click", async () => { const u = await Dash.fileUrl(url, files); if (u) { const l = el("a", { href: u, download: a.name || "" }); document.body.append(l); l.click(); l.remove(); } else heard(t("It could not be read.")); });
            pics.push(el("p", {}, b));
          }
        }
        stage.replaceChildren(theirs("h3", title), ...pics);
        if (!quiet && f) show(ctx, held, f);
      };
      // A feature chosen on the map shows its own attachments.
      ctx.map.on("singleclick", e => {
        const hit = ctx.map.forEachFeatureAtPixel(e.pixel, (f, layer) => (layer === held.layer ? f : undefined), { hitTolerance: 4 });
        const i = hit ? groups.findIndex(g => String(g.parentObjectId) === String(hit.get(oid))) : -1;
        if (i >= 0) choose(i, true);
      });
      add(box, p.bar, stage);
      await choose(0, true);
    });

    // ---------------------------------------------------------------------------------------------- smaller maps

    let made = 0;
    const until = async f => { for (let i = 0; i < 400; i++) { const v = f(); if (v) return v; await new Promise(r => setTimeout(r, 25)); } return null; };
    follow("insets", async (w, box, ctx) => {
      const c = w.config || {}, places = (c.places || []).filter(p => p && p.extent);
      if (!places.length) { add(box, el("p.giHint", {}, "No smaller maps are set yet.")); return; }
      add(box, el("div.giStack", {}, places.map(p => {
        const host = el("div.giInset"), title = String(p.title || "").trim();
        const b = button(title ? "" : "Show on the main map", async () => { await Dash.fitMap(ctx.widget.id, p.extent); heard(t("The main map shows {0}.", `\u2068${title}\u2069`)); });
        if (title) { add(b, theirs("span", title)); b.title = t("Show on the main map"); }
        const id = `giInset${++made}`;
        Dash.addMap({ id, itemId: c.itemId, name: title, caption: "", showNavigation: false, showPopup: false, layers: [], mapTools: [] });
        requestAnimationFrame(async () => {
          Dash.drawInto(id, host);
          const small = await (await until(() => Dash.state.maps.get(id)));
          if (!small) return;
          await Dash.fitMap(id, p.extent);
          // A picture of the place: the wheel and a drag over it belong to the panel.
          for (const x of [...small.map.getInteractions().getArray()]) small.map.removeInteraction(x);
          const port = host.querySelector(".ol-viewport");
          if (port) port.tabIndex = -1;
        });
        return el("figure.giInsetBox", {}, host, el("figcaption", {}, b));
      })));
    });

    // ------------------------------------------------------------------------------------------- maps that move together

    DRAW["graticula/together"] = (w, frame) => {
      const c = w.config || {}, input = el("input", { type: "checkbox" });
      const box = el("div.giTogether", {}, el("label.giCheck", {}, input, el("span", {}, "The maps move together")));
      add(frame, box);
      input.checked = kept("together", () => ({ on: c.on !== false })).on;
      if (state.designing) return;
      Promise.all((c.maps || []).map((_, i) => mapOf(w, i))).then(all => {
        const maps = all.filter(Boolean).map(x => x.map);
        if (maps.length < 2) { box.hidden = true; return; }
        let busy = false;
        const from = m => {
          if (busy || !input.checked || !box.isConnected) return;
          busy = true;
          const v = m.getView();
          for (const o of maps) if (o !== m) { const x = o.getView(); x.setCenter(v.getCenter()); x.setResolution(v.getResolution()); x.setRotation(v.getRotation()); }
          busy = false;
        };
        for (const m of maps) for (const k of ["change:center", "change:resolution", "change:rotation"]) m.getView().on(k, () => from(m));
        input.addEventListener("change", () => { kept("together", () => ({})).on = input.checked; from(maps[0]); });
        from(maps[0]);
      });
    };

    // ----------------------------------------------------------------------------------------------- slides over a map

    follow("exhibit", async (w, box, ctx) => {
      const c = w.config || {};
      const extentOf = v => { if (!v) return null; if (v.xmin !== undefined) return v; const a = I.areaState(v, false); return a.initialMapState ? a.initialMapState.extent : null; };
      const own = (c.slides || []).filter(s => s && typeof s === "object").map(s => ({ title: String(s.title || ""), text: String(s.text || s.content || ""), extent: extentOf(s.extent || s.viewpoint), layers: s.layers }));
      const slides = own.length ? own : (ctx.webmap.bookmarks || []).map(b => ({ title: b.name || "", text: "", extent: extentOf(b.extent || (b.viewpoint && b.viewpoint.targetGeometry)) }));
      if (!slides.length) { add(box, el("p.giHint", {}, "No slides are set yet, and the map has no bookmarks to show in their place.")); return; }
      const start = new Map([...ctx.layers].map(([id, l]) => [String(id), l.layer ? l.layer.getVisible() : false]));
      const title = theirs("h3", ""), words = el("div.giWords", { translate: "no", dir: "auto" });
      const now = kept("exhibit", () => ({ at: 0 }));
      let timer = null;
      const p = pager(() => slides.length, d => { stop(); go(now.at + d); }, "Slide {0} of {1}");
      const stop = () => { clearInterval(timer); timer = null; if (play) play.textContent = t("Play"); };
      const play = c.play ? button("Play", () => (timer ? stop() : begin())) : null;
      const begin = () => { play.textContent = t("Pause"); timer = setInterval(() => { if (!box.isConnected) { stop(); return; } go((now.at + 1) % slides.length); }, Math.max(2, c.seconds || 5) * 1000); };
      const go = i => {
        now.at = Math.max(0, Math.min(slides.length - 1, i));
        const s = slides[now.at];
        title.textContent = s.title;
        title.hidden = !s.title;
        words.innerHTML = D.sanitizeHtml(/<\w/.test(s.text) ? s.text : `<p>${h(s.text)}</p>`);
        words.hidden = !s.text.trim();
        p.set(now.at, false, s.title);
        if (jump) jump.value = String(now.at);
        const on = new Map((Array.isArray(s.layers) ? s.layers : []).map(l => [String(l.id), l.visible !== false]));
        for (const [id, l] of ctx.layers) if (l.layer) l.layer.setVisible(on.size ? on.get(String(id)) === true : start.get(String(id)));
        if (s.extent) Dash.fitMap(ctx.widget.id, s.extent);
      };
      const jump = c.contents !== false && slides.length > 1 ? el("select", { "aria-label": t("Go to a slide") }, slides.map((s, i) => { const o = theirs("option", s.title || t("Slide {0}", number(i + 1)), { value: String(i) }); if (!s.title) o.removeAttribute("translate"); return o; })) : null;
      if (jump) jump.addEventListener("change", () => { stop(); go(Number(jump.value)); });
      if (play) p.bar.append(play);
      if (jump) p.bar.append(jump);
      add(box, el("div.giSlide", {}, title, words), p.bar);
      go(now.at);
      if (play && !calm()) begin();
    });

    // ------------------------------------------------------------------------------------------------------ a set of items

    const PAGE = { "StoryMap": "/studio/story.html?id=", "Dashboard": "/studio/dashboard.html?id=", "Web Experience": "/studio/experience.html?id=", "Web Mapping Application": "/studio/experience.html?id=" };
    const KIND = { "Web Map": "Map", "Web Scene": "Scene", "StoryMap": "Story", "Web Experience": "Experience", "Web Mapping Application": "App" };
    const glyph = d => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">${d}</svg>`;
    const GLYPH = {
      "Web Map": glyph('<path d="M3 6l6-2 6 2 6-2v14l-6 2-6-2-6 2zM9 4v14M15 6v14"/>'), "Web Scene": glyph('<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c-5 5-5 13 0 18M12 3c5 5 5 13 0 18"/>'),
      "StoryMap": glyph('<path d="M12 6c-2-1.5-5-2-9-2v14c4 0 7 .5 9 2 2-1.5 5-2 9-2V4c-4 0-7 .5-9 2zM12 6v14"/>'), "Dashboard": glyph('<rect x="3" y="4" width="18" height="16" rx="1.5"/><path d="M7 16v-4M11 16V8M15 16v-6"/>'),
      "Image": glyph('<rect x="3" y="4" width="18" height="16" rx="1.5"/><path d="M4 17l5-6 4 4 3-3 4 5"/><circle cx="16" cy="9" r="1.5"/>'),
      other: glyph('<rect x="3" y="4" width="18" height="16" rx="1.5"/><path d="M3 9h18"/>'),
    };
    DRAW["graticula/items"] = (w, frame) => {
      const c = w.config || {}, box = el("div.giItems"), wait = el("p.giHint", { role: "status" }, "Loading…");
      add(box, wait);
      add(frame, box);
      const files = new Map();
      const thumb = i => { const pic = el("span.giThumb", { "aria-hidden": "true" }); if (!i.thumbnail) pic.innerHTML = GLYPH[i.type] || GLYPH.other; if (i.thumbnail) Dash.fileUrl(`/sharing/rest/content/items/${encodeURIComponent(i.id)}/info/${i.thumbnail}`, files).then(u => { if (u) add(pic, el("img", { src: u, alt: "" })); }); return pic; };
      const away = (url, title) => el("p.giHint", {}, el("a", { href: url, target: "_blank", rel: "noopener noreferrer" }, title ? theirs("span", title) : "Open it in a new tab"), " ", el("span", {}, "(opens in a new tab)"));
      /** One item as its reader sees it: its own page here, a file, or the way to where it is. */
      function shown(i) {
        const frameTo = src => el("iframe", { src, title: i.title, allow: "fullscreen" });
        const q = Object.entries(c.tools || {}).filter(([, v]) => typeof v === "boolean").map(([k, v]) => `${v ? "" : "-"}${k}`).join(",");
        const theme = c.tools && c.tools.theme === "dark" ? "&theme=dark" : "";
        if (i.type === "Web Map") return frameTo(`/studio/experience.html?instant=basic&webmap=${encodeURIComponent(i.id)}&tools=${encodeURIComponent(q)}${theme}`);
        if (i.type === "Web Scene") return frameTo(`/studio/experience.html?instant=3dviewer&webscene=${encodeURIComponent(i.id)}&tools=${encodeURIComponent(q)}${theme}`);
        if (i.type === "Web Mapping Application" && !I.isInstant(i)) return i.url && D.safeUrl(i.url) ? other(i.url, i.title) : away(`/studio/content/${encodeURIComponent(i.id)}`, i.title);
        if (PAGE[i.type]) return frameTo(PAGE[i.type] + encodeURIComponent(i.id));
        if (i.type === "Form") return frameTo(`/forms/${encodeURIComponent(i.id)}`);
        if (/^(Image|PDF)$/.test(i.type)) {
          const host = el("div.giFile", {}, el("p.giHint", { role: "status" }, "Loading…"));
          Dash.fileUrl(`/sharing/rest/content/items/${encodeURIComponent(i.id)}/data`, files).then(u => host.replaceChildren(!u ? el("p.giHint", {}, "It could not be read.") : i.type === "Image" ? el("img", { src: u, alt: i.title }) : el("iframe", { src: u, title: i.title })));
          return host;
        }
        return i.url && /^https?:/i.test(i.url) ? other(i.url, i.title) : away(`/studio/content/${encodeURIComponent(i.id)}`, i.title);
      }
      function other(url, title) { return kit.mayShow(url) ? el("iframe", { src: url, title, referrerpolicy: "no-referrer", allow: "fullscreen" }) : away(url, title); }

      (async () => {
        let items = [];
        if (c.group) {
          const answer = await Dash.api("/sharing/rest/search", { f: "json", q: `group:${c.group}`, num: 100, sortField: "title", sortOrder: "asc" });
          items = (answer.results || []).map(i => ({ ...i, words: i.snippet || "" }));
        }
        const missing = [];
        for (const i of await Promise.all((c.items || []).map(async g => {
          if (!g.id) return { id: "", type: "", title: g.title || g.url, words: g.description || "", url: g.url };
          try { const i = await Dash.itemOf(g.id); return { ...i, title: g.title || i.title, words: g.description || i.snippet || "" }; } catch { missing.push(g); return null; }
        }))) if (i && !items.some(x => x.id && x.id === i.id)) items.push(i);
        if (!items.length) { wait.textContent = missing.length ? kit.state.me && kit.state.me.authenticated ? "None of its items could be opened with your account." : "None of its items is shared with everyone." : "Nothing is chosen to show here yet."; return; }
        wait.remove();
        const layout = c.layout, uid = `gi-it-${++made}`;
        const at = kept("items", () => ({ at: 0, words: "", type: "" }));
        if (at.at >= items.length) at.at = 0;
        const name = i => theirs("span", i.title || i.id);
        const lost = missing.length ? el("p.giHint", {}, !(kit.state.me && kit.state.me.authenticated) ? (missing.length === 1 ? t("One item is not shared with everyone.") : t("{0} items are not shared with everyone.", number(missing.length))) : missing.length === 1 ? t("One item could not be opened with your account.") : t("{0} items could not be opened with your account.", number(missing.length))) : null;

        if (layout === "gallery") {
          const find = el("input", { type: "search", id: `${uid}-q` }), types = [...new Set(items.map(i => i.type))].filter(Boolean).sort(), kind = el("select", { id: `${uid}-k` }, el("option", { value: "" }, "Every kind"), types.map(x => el("option", { value: x }, KIND[x] || x)));
          const says = el("p.giHint", { role: "status" }), list = el("ul.giCards"), all = el("div.giGallery", {}, el("div.giRow", {}, el("label.giEnd", {}, el("span", {}, "Search"), find), types.length > 1 ? el("label.giEnd", {}, el("span", {}, "Kind"), kind) : null), says, list, lost), one = el("div.giOne", { hidden: true });
          let opened = null;
          const draw = () => {
            const words = find.value.trim().toLocaleLowerCase(lang()), kept2 = items.filter(i => (!kind.value || i.type === kind.value) && (!words || `${i.title} ${i.words} ${(i.tags || []).join(" ")}`.toLocaleLowerCase(lang()).includes(words)));
            says.textContent = !kept2.length ? t("Nothing matches. Try other words, or every kind.") : kept2.length === 1 ? t("1 item.") : t("{0} items.", number(kept2.length));
            list.replaceChildren(...kept2.map(i => { const b = el("button.giCard", { type: "button" }, thumb(i), theirs("b", i.title || i.id), i.words ? theirs("span.giHint", D.stripTags(i.words)) : null, i.type ? el("span.giKind", {}, KIND[i.type] || i.type) : null); b.addEventListener("click", () => open(i, b)); return el("li", {}, b); }));
          };
          const open = (i, b) => {
            opened = b;
            const back = button("Back to the items", () => { one.hidden = true; one.replaceChildren(); all.hidden = false; opened && opened.focus(); });
            one.replaceChildren(el("div.giRow", {}, back, theirs("h3", i.title || "")), el("div.giStage", {}, shown(i)));
            all.hidden = true; one.hidden = false;
            back.focus();
          };
          find.addEventListener("input", draw); kind.addEventListener("change", draw);
          add(box, all, one);
          draw();
          return;
        }

        const stage = el("div.giStage", { id: `${uid}-p` }), words = theirs("p.giSays", "");
        const show = (i, focus) => {
          at.at = i;
          stage.replaceChildren(shown(items[i]));
          words.textContent = D.stripTags(items[i].words || "");
          words.hidden = !words.textContent;
          mark(i, focus);
        };
        let mark = () => {};
        if (layout === "carousel") {
          const title = theirs("h3", ""), p = pager(() => items.length, d => show((at.at + d + items.length) % items.length));
          mark = i => { title.textContent = items[i].title || ""; p.set(i, true, items[i].title || ""); };
          box.classList.add("carousel");
          add(box, stage, el("div.giFoot", {}, title, words, p.bar, lost));
        } else if (layout === "accordion") {
          const list = el("ul.giSide");
          items.forEach((it, i) => { const b = el("button", { type: "button" }, thumb(it), name(it)); b.addEventListener("click", () => show(i)); add(list, el("li", {}, b)); });
          mark = i => [...list.querySelectorAll("button")].forEach((b, k) => { if (k === i) b.setAttribute("aria-current", "true"); else b.removeAttribute("aria-current"); });
          box.classList.add("beside");
          add(box, el("nav.giNav", { "aria-label": t("Items") }, list, words, lost), stage);
        } else {
          const list = el("div.giTabs", { role: "tablist", "aria-label": t("Items") });
          const tabs = items.map((it, i) => { const b = el("button", { type: "button", role: "tab", id: `${uid}-t${i}`, "aria-controls": stage.id }, name(it)); b.addEventListener("click", () => show(i)); add(list, b); return b; });
          list.addEventListener("keydown", e => {
            const rtl = getComputedStyle(list).direction === "rtl", step = { ArrowRight: rtl ? -1 : 1, ArrowLeft: rtl ? 1 : -1 }[e.key];
            const to = step ? (at.at + step + items.length) % items.length : e.key === "Home" ? 0 : e.key === "End" ? items.length - 1 : null;
            if (to === null) return;
            e.preventDefault();
            show(to, true);
          });
          mark = (i, focus) => { tabs.forEach((b, k) => { b.setAttribute("aria-selected", String(k === i)); b.tabIndex = k === i ? 0 : -1; }); stage.setAttribute("aria-labelledby", tabs[i].id); if (focus) tabs[i].focus(); tabs[i].scrollIntoView({ block: "nearest", inline: "nearest" }); };
          stage.setAttribute("role", "tabpanel");
          add(box, list, words, lost, stage);
          box.prepend(list);
        }
        show(at.at);
      })().catch(e => { box.replaceChildren(el("p.giHint", { role: "status" }, t("Its items could not be read: {0}", e.message || ""))); });
    };

    // ----------------------------------------------------------------------------------- the cover, the welcome, the names

    /** A window over the app: Escape and its button close it, and the focus goes to the page under it. */
    function over(cls, label, kids, then) {
      const box = el(`dialog.${cls}`, { "aria-label": label }, kids);
      document.body.append(box);
      box.addEventListener("close", () => { box.remove(); if (then) then(); else document.querySelector("main.xbPage")?.focus({ preventScroll: true }); });
      // In the settings' preview it stands open without taking the focus: its author is typing in the form beside it.
      if (window.GraticulaInstantFrame) { box.classList.add("still"); box.setAttribute("open", ""); } else box.showModal();
      return box;
    }
    function cover(c, then) {
      const go = el("button.giEnter", { type: "button" });
      go.textContent = c.button;
      if (c.buttonColour) go.style.background = c.buttonColour;
      if (c.buttonInk) go.style.color = c.buttonInk;
      const title = theirs("h2", c.title), sub = theirs("p.giSub", c.subtitle);
      if (c.titleColour) title.style.color = c.titleColour;
      if (c.subtitleColour) sub.style.color = c.subtitleColour;
      const words = theirs("div.giWords", "");
      words.innerHTML = D.sanitizeHtml(/<\w/.test(c.description) ? c.description : c.description ? `<p>${h(c.description)}</p>` : "");
      if (c.subtitleColour) words.style.color = c.subtitleColour;
      const place = /left|start/i.test(c.place) ? "start" : /right|end/i.test(c.place) ? "end" : "center";
      const box = over("giCover", c.title || t("Cover"), [el(`div.giCoverText.at-${place}`, {}, c.title ? title : null, c.subtitle ? sub : null, c.description ? words : null, go)], then);
      box.style.background = c.background;
      if (c.image) { const own = new URL(c.image, location.href).origin === location.origin; (own ? Dash.fileUrl(c.image, new Map()) : Promise.resolve(kit.mayShow(c.image) ? c.image : null)).then(u => { if (u) { box.style.backgroundImage = `url("${String(u).replace(/["\\\n]/g, encodeURIComponent)}")`; box.classList.add("pictured"); } }); }
      go.addEventListener("click", () => box.close());
      if (box.matches(":modal")) go.focus();
    }
    function welcome(c) {
      const words = theirs("div.giWords", "");
      words.innerHTML = D.sanitizeHtml(c.body);
      const go = el("button.giEnter", { type: "button" });
      go.textContent = c.button;
      const box = over("giWelcome", c.title, [theirs("h2", c.title), words, el("p.giFootRow", {}, go)]);
      go.addEventListener("click", () => box.close());
      if (box.matches(":modal")) go.focus();
    }

    /** Names under the pointer: what the feature under it is called, for the pointer only — its pop-up says it to all. */
    async function hover(id) {
      if (!(await whenMap(id))) return;
      const ctx = await Dash.state.maps.get(id), tip = theirs("div.giTip", "", { "aria-hidden": "true", hidden: "" }), host = ctx.map.getTargetElement();
      add(host, tip);
      ctx.map.on("pointermove", e => {
        if (e.dragging) { tip.hidden = true; return; }
        const hit = ctx.map.forEachFeatureAtPixel(e.pixel, (f, layer) => { const held = [...ctx.layers.values()].find(l => l.layer === layer); return held ? { f, held } : undefined; }, { hitTolerance: 3 });
        tip.hidden = !hit;
        if (!hit) return;
        tip.textContent = titleOf(hit.held, hit.f);
        tip.style.transform = `translate(${Math.min(e.pixel[0] + 14, host.clientWidth - tip.offsetWidth - 4)}px, ${Math.max(4, e.pixel[1] - 30)}px)`;
      });
      host.addEventListener("pointerleave", () => { tip.hidden = true; });
    }

    /** What an app does once its page is drawn: its filters on, its names, its panel shut, its cover once. */
    function drawn(raw, { open = null } = {}) {
      for (const [id, w] of Object.entries(raw.widgets || {})) {
        const own = w.instant && typeof w.instant === "object" ? w.instant : {};
        if (own.hover) hover(id);
        if (own.closed) document.querySelector(`[data-sidebar="${CSS.escape(id)}"] > .xbToggle`)?.click();
        // Its filters hold from the start, whether or not their panel was opened.
        if (w.uri === "widgets/graticula/filter/") { const where = filterWheres((w.config || {}).filters, answersOf((w.config || {}).filters)); if (where.size) mapOf(w).then(ctx => ctx && condition(ctx, "filter", where)); }
        if (own.words) document.querySelector(`[data-widget="${CSS.escape(id)}"]`)?.classList.add("giAbout");
        if (own.head) document.querySelector(`[data-widget="${CSS.escape(id)}"]`)?.classList.add("giHead");
        if (own.directions === false) document.querySelector(`[data-widget="${CSS.escape(id)}"]`)?.classList.add("giNoWay");
      }
      const first = open !== null ? open : state.instantOpened ? "" : "all";
      state.instantOpened = true;
      const c = /all|cover/.test(first) ? raw.instantCover : null, g = /all|welcome/.test(first) ? raw.instantWelcome : null;
      if (c) cover(c, g ? () => welcome(g) : null); else if (g) welcome(g);
    }
    window.GraticulaInstantTools.install(DRAW, { ...kit, state, h, t }, { el, add, theirs, button, pressed, off, number, calm, mapOf, condition, latest, kept });
    return { drawn };
  }

  window.GraticulaInstantWidgets = { install };
})();
