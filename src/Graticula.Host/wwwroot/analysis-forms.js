/*
  The questions of the analysis tools the server's catalogue describes — ADR-376 §5.11.

  <b>One form for a hundred tools.</b> analysis.js asks eight tools' questions in markup of its own. The rest — hot spots,
  drive times, watersheds, classifiers — are asked from what the server says each takes: the parameters, their kinds, their
  words and what is usual for each. A tool added to hosted-tasks.json has its form with it, and this file is not touched.

  Here: which tools suit a layer, a tool's questions, what they send, and why they cannot be sent. analysis.js holds the
  dialog, the run and the result; the pages hold what a result becomes.
*/
(() => {
  const $ = id => document.getElementById(id);
  const h = value => String(value ?? "").replace(/[&<>"']/g,
    c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

  /** The headings, in the order the tools are listed under them. */
  const CATEGORIES = {
    summarize: "Summarize data", find: "Find locations", proximity: "Use proximity", patterns: "Analyze patterns",
    manage: "Manage data", terrain: "Analyze terrain", hydrology: "Hydrology", distance: "Distance", image: "Analyze images",
    multidimensional: "Multidimensional images", learning: "Deep learning", collections: "Image collections",
  };

  /** What a tool that starts from features needs them to be, where it is not anything. */
  const NEEDS = {
    FindPointClusters: ["points"], EightyTwentyAnalysis: ["points"], FindHotSpots: ["points", "polygons"], FindOutliers: ["points", "polygons"],
    InterpolatePoints: ["points"], CalculateDensity: ["points", "lines"], CreateViewshed: ["points"], GeodesicViewshed: ["points"],
    CreateWatersheds: ["points"], TraceDownstream: ["points"], ChooseBestFacilities: ["points"], CreateDriveTimeAreas: ["points"],
    ConnectOriginsToDestinations: ["points"], PlanRoutes: ["points"], ZonalStatistics: ["polygons"], SummarizeRasterWithin: ["polygons"],
    ZonalStatisticsAsTable: ["polygons"], ZonalGeometryAsTable: ["polygons"], TabulateArea: ["polygons"],
  };

  /** What a layer beside the first must be, by the parameter that asks for it. */
  const HOLDS = {
    boundingPolygonLayer: "polygons", aggregationPolygonLayer: "polygons", polygonBarrierLayer: "polygons", inComparisonFeatures: "polygons",
    inputMaskPolygons: "polygons", maskFeatures: "polygons", inputZoneLayer: "polygons", areaOfInterest: "polygons", pointBarrierLayer: "points",
    lineBarrierLayer: "lines", predictAtPointLayer: "points", startLayer: "points", endLayer: "points", demandLocationsLayer: "points",
    candidateFacilitiesLayer: "points", requiredFacilitiesLayer: "points", destinationsLayer: "points", originsLayer: "points",
  };

  /** What a tool asks before More options, in order, where what the catalogue requires does not say it well. */
  const FRONT = {
    ChooseBestFacilities: ["goal", "demandLocationsLayer", "requiredFacilitiesLayer", "candidateFacilitiesLayer", "candidateCount", "maxTravelRange", "maxTravelRangeUnits"],
  };

  /** The kind of item a parameter names. */
  const ITEMS = { in_folder: "Image Collection", routeData: "File Geodatabase" };
  const itemType = p => p.type === "spectra" ? "Spectral Library" : ITEMS[p.name] || "Deep Learning Package";

  const LAYERS = ["features", "featuresList", "raster", "rasters", "rasterOrFeatures"];
  const isLayer = p => LAYERS.includes(p.type);
  const takes = (p, kind) => kind === "image" ? ["raster", "rasters", "rasterOrFeatures"].includes(p.type)
    : ["features", "featuresList", "rasterOrFeatures"].includes(p.type);

  /** What the tools that train answered here, offered to the tools that use it. */
  const remembered = {};

  /** The server's list, read once for a page. */
  let catalogue = null;
  async function load(fetch) {
    catalogue ??= fetch("/content/analysis-tools").catch(e => { catalogue = null; throw e; });
    const listed = await catalogue;
    return {
      unavailable: listed.unavailable || null,
      tools: listed.tools.filter(t => !listed.unavailable || t.own).map(t => ({
        task: t.name, service: t.service, label: t.label, says: t.description, category: t.category, keywords: t.keywords || "", parameters: t.parameters || [],
        results: t.results, changes: listed.changes.includes(t.name),
        names: !t.own && !listed.changes.includes(t.name) && t.results.some(r => r.kind !== "value") || t.name === "CreateImageCollection",
        catalogue: true, short: t.name.replace(/(?<=[a-z0-9])(?=[A-Z])/g, "_").toLowerCase(),
        key: `${t.service}.${t.name}`,
      })),
    };
  }

  /** The parameter the layer opened stands for: the first that takes its kind. Null for a tool it does not suit. */
  function starts(tool, layer) {
    if (layer.kind !== "image" && NEEDS[tool.task] && !NEEDS[tool.task].includes(layer.kind)) return null;
    const able = tool.parameters.filter(p => takes(p, layer.kind) && (!HOLDS[p.name] || HOLDS[p.name] === layer.kind));
    // An image opened is what is summarized, not the zones it is summarized by, though those are asked first.
    return (layer.kind === "image" && able.find(p => !/zone/i.test(p.name))) || able[0] || null;
  }

  /** Whether a tool is offered on a layer: it can start from it, or starts from no layer at all. */
  const suits = (tool, layer) => Boolean(starts(tool, layer)) || !tool.parameters.some(isLayer);

  // ---------------------------------------------------------------------------------------------- the questions

  let tool = null;
  let around = null; // { layer, layers: feature layers, images: () => Promise, items: type => Promise, fetch }
  let images = null;
  let drawing = 0;

  const id = p => `azp_${p.name}`;
  const hintOf = p => p.hint ? `<span class="hint" id="${id(p)}Hint">${h(p.hint)}</span>` : "";
  const described = p => p.hint ? ` aria-describedby="${id(p)}Hint"` : "";
  const mark = p => p.required ? "" : ` <span class="optional"${p.requiredWhen ? ` data-az-mark="${h(p.name)}"` : ""}>(optional)</span>`;

  /** What a parameter that decides about another says now: a tick, or a choice. */
  function saysNow(name) {
    const p = tool.parameters.find(x => x.name === name);
    const control = $(id(p));
    return !control ? p.default || "" : control.type === "checkbox" ? String(control.checked) : control.value || p.default || "";
  }

  /** Whether a run needs it: always, or while what the catalogue names is as it says. */
  const needed = p => Boolean(p.required || (p.requiredWhen && p.requiredWhen.is.includes(saysNow(p.requiredWhen.parameter))));

  /** What is usual, as a reader would type it; nothing where the usual is no limit. */
  const NO_LIMIT = ["2147483647.0", "525600.0"];
  const usual = p => !p.default || NO_LIMIT.includes(p.default) ? "" : p.default.replace(/^\[|\]$/g, "").replace(/^(-?\d+)\.0$/, "$1");
  const named = p => `<label for="${id(p)}">${h(p.label)}${mark(p)}</label>`;
  const options = (list, chosen, none) => (none === undefined ? "" : `<option value="">${h(none)}</option>`)
    + list.map(o => `<option value="${h(o.value)}"${o.own ? ' translate="no"' : ""}${o.value === chosen ? " selected" : ""}>${h(o.label)}</option>`).join("");

  const UNITS = [["Meters", "Meters"], ["Kilometers", "Kilometers"], ["Feet", "Feet"], ["Miles", "Miles"], ["Yards", "Yards"]]
    .map(([value, label]) => ({ value, label }));

  /** The layers and images a parameter may name, the one opened first. */
  function candidates(p) {
    const own = takes(p, around.layer.kind) && (!HOLDS[p.name] || HOLDS[p.name] === around.layer.kind)
      ? [{ value: around.layer.url, label: around.layer.name, own: true }] : [];
    const layers = p.type === "raster" || p.type === "rasters" ? []
      : around.layers.filter(l => !HOLDS[p.name] || l.kind === HOLDS[p.name]).map(l => ({ value: l.url, label: l.shown || l.title, own: true }));
    const pictures = p.type === "features" || p.type === "featuresList" ? []
      : (images || []).map(i => ({ value: i.url, label: i.title, own: true }));
    return { own, layers, pictures: pictures.filter(i => i.value !== around.layer.url) };
  }

  function layerOptions(p, chosen) {
    const { own, layers, pictures } = candidates(p);
    const none = p.required || p.requiredWhen ? (p.type.startsWith("raster") && p.type !== "rasterOrFeatures" ? "Choose an image" : "Choose a layer") : "None";
    const waiting = images === null && p.type !== "features" && p.type !== "featuresList" ? `<option value="" disabled>Reading the images…</option>` : "";
    return options(own, chosen, none)
      + (layers.length && pictures.length
        ? `<optgroup label="Layers">${options(layers, chosen)}</optgroup><optgroup label="Images">${options(pictures, chosen)}</optgroup>`
        : options([...layers, ...pictures], chosen)) + waiting;
  }

  let rows = 0;
  /** Every control of a row has a name of its own, so a refusal can be tied to it. */
  function identify(box) {
    for (const one of box.querySelectorAll(":is(select, input):not([id])")) one.id = `azr_${++rows}`;
  }

  /** One row of a list of layers: which, and a button that takes the row away. */
  const listRow = (p, n, chosen) => `<div class="azitem" data-az-row="${h(p.name)}">
      <select aria-label="${h(say(p.label))} ${n + 1}" data-az-list="${h(p.name)}">${layerOptions(p, chosen)}</select>
      <button type="button" class="ghost" data-az-remove aria-label="${h(say("Remove {0}", `${say(p.label)} ${n + 1}`))}">Remove</button></div>`;

  const RELATIONS = [["where", "has values where"], ["intersects", "meets"], ["notIntersects", "does not meet"], ["withinDistance", "is within a distance of"],
    ["notWithinDistance", "is not within a distance of"], ["contains", "contains"], ["notContains", "does not contain"], ["within", "is within"],
    ["notWithin", "is not within"], ["nearest", "is the nearest to"]].map(([value, label]) => ({ value, label }));

  const conditionRow = n => `<fieldset class="azitem azcondition" data-az-row="expressions"><legend>Condition ${n + 1}</legend>
      ${n ? `<select data-c="operator" aria-label="And, or">${options([{ value: "and", label: "And" }, { value: "or", label: "Or" }], "and")}</select>` : ""}
      <select data-c="layer" aria-label="Layer"></select>
      <select data-c="relation" aria-label="Must">${options(RELATIONS, "where")}</select>
      <input type="text" data-c="where" aria-label="Condition on values" placeholder="POP &gt; 1000" autocomplete="off" spellcheck="false">
      <span data-c="place" hidden><select data-c="selecting" aria-label="The other layer"></select></span>
      <span data-c="far" hidden><input type="text" inputmode="decimal" data-c="distance" aria-label="Distance" value="1"><select data-c="units" aria-label="Units">${options(UNITS, "Kilometers")}</select></span>
      ${n ? `<button type="button" class="ghost" data-az-remove aria-label="Remove condition ${n + 1}">Remove</button>` : ""}</fieldset>`;

  const pairRow = (p, n) => `<div class="azitem" data-az-row="${h(p.name)}">
      <select data-c="a" data-az-of="${h(p.of[0])}" aria-label="${h(say("{0}, first layer", `${say(p.label)} ${n + 1}`))}"></select>
      <select data-c="b" data-az-of="${h(p.of[1])}" aria-label="${h(say("{0}, second layer", `${say(p.label)} ${n + 1}`))}"></select>
      <button type="button" class="ghost" data-az-remove aria-label="Remove pair ${n + 1}">Remove</button></div>`;

  const variableRow = (p, n) => `<div class="azitem" data-az-row="${h(p.name)}">
      <span class="aznamed"><span aria-hidden="true">Field</span><select data-c="field" data-az-of="${h(p.of[0])}" data-az-numbers aria-label="Field ${n + 1}"></select></span>
      <span class="aznamed azshort"><span aria-hidden="true">Weight</span><input type="text" inputmode="decimal" data-c="weight" value="1" aria-label="Weight of field ${n + 1}"></span>
      <label class="check"><input type="checkbox" data-c="reverse"> <span>Reversed</span></label>
      <button type="button" class="ghost" data-az-remove aria-label="Remove field ${n + 1}">Remove</button></div>`;

  /** A row as it is first drawn, by how its parameter is asked for. */
  const rowFor = (p, n) => ({ layers: () => listRow(p, n, ""), conditions: () => conditionRow(n), pairs: () => pairRow(p, n), variables: () => variableRow(p, n) }[how(p)]());

  /** One row went: the others are called what they would be, had they been drawn where they now stand. */
  function renumber(p, holder) {
    const said = "legend, select, input, button";
    [...holder.children].forEach((row, n) => {
      const fresh = document.createElement("div");
      fresh.innerHTML = rowFor(p, n);
      const now = fresh.querySelectorAll(said);
      row.querySelectorAll(said).forEach((one, i) => {
        if (one.tagName === "LEGEND") one.textContent = now[i].textContent;
        else if (now[i].hasAttribute("aria-label")) one.setAttribute("aria-label", now[i].getAttribute("aria-label"));
      });
    });
  }

  /** How a parameter is asked for: said by the catalogue, or by its type. */
  const how = p => p.as || (isLayer(p) ? (p.type === "featuresList" || p.type === "rasters" ? "layers" : "layer")
    : p.type === "item" || p.type === "spectra" ? "item" : p.type === "field" ? "field" : p.type === "fields" ? "fields"
    : p.type === "boolean" ? "check" : p.type === "distance" ? "distance" : p.offers ? "offers" : p.type === "json" ? "json"
    : p.type === "number" || p.type === "integer" ? "number" : "text");

  /** A parameter's question. */
  function ask(p, first) {
    const box = inner => `<div class="stacked" data-az-param="${h(p.name)}">${inner}</div>`;
    const group = (inner, add) => `<fieldset class="offered" data-az-param="${h(p.name)}"${described(p)}><legend>${h(p.label)}${mark(p)}</legend>
      <div data-az-rows>${inner}</div>${add ? `<button type="button" data-az-add="${h(p.name)}">${add}</button>` : ""}${hintOf(p)}</fieldset>`;

    switch (how(p)) {
      case "layer":
        return box(`${named(p)}<select id="${id(p)}"${described(p)}>${layerOptions(p, first ? around.layer.url : "")}</select>${hintOf(p)}`);
      case "layers":
        return group(listRow(p, 0, first ? around.layer.url : ""), p.type === "rasters" ? "Add an image" : "Add a layer");
      case "item":
        return box(`${named(p)}<select id="${id(p)}" data-az-items="${h(itemType(p))}"${described(p)}><option value="">${p.required || p.requiredWhen ? "Reading Content…" : "None"}</option></select>${hintOf(p)}`);
      case "field":
        return box(`${named(p)}<select id="${id(p)}" data-az-of="${h(p.of?.[0] || "")}"${described(p)}></select>${hintOf(p)}`);
      case "fields":
        return group(`<div data-az-boxes="${h(p.of?.[0] || "")}"></div>`);
      case "summary":
        return group(`<div data-az-boxes="${h(p.of?.[0] || "")}" data-az-numbers></div>
          <div class="stacked"><label for="${id(p)}">As</label><select id="${id(p)}">${options(
            [["Sum", "Total"], ["Mean", "Average"], ["Min", "Smallest"], ["Max", "Largest"], ["Stddev", "Standard deviation"]].map(([value, label]) => ({ value, label })), "Sum")}</select></div>`);
      case "variables":
        return group(variableRow(p, 0) + variableRow(p, 1), "Add a field");
      case "pairs":
        return group("", "Add a pair");
      case "conditions":
        return group(conditionRow(0), "Add a condition");
      case "samples":
        return box(`${named(p)}<select id="${id(p)}">${options(around.layers.filter(l => l.kind === "polygons").map(l => ({ value: l.url, label: l.shown || l.title, own: true })), "", "Choose a polygon layer")}</select>`)
          + `<div class="azrow"><div class="stacked"><label for="${id(p)}_name">Class name field</label><select id="${id(p)}_name" data-az-of="${h(p.name)}"></select></div>
            <div class="stacked"><label for="${id(p)}_value">Class number field</label><select id="${id(p)}_value" data-az-of="${h(p.name)}" data-az-numbers></select></div></div>`;
      case "checks":
        return group(p.offers.map((o, n) => `<label class="check"><input type="checkbox" data-az-check="${h(o.value)}"${n ? "" : " checked"}> <span>${h(o.label)}</span></label>`).join(""));
      case "check":
        return `<label class="check" data-az-param="${h(p.name)}"><input type="checkbox" id="${id(p)}"${p.default === "true" ? " checked" : ""}> <span>${h(p.label)}</span></label>`;
      case "distance":
        return `<div class="azrow" data-az-param="${h(p.name)}"><div class="stacked">${named(p)}<input type="text" id="${id(p)}" inputmode="decimal" autocomplete="off"${described(p)}>${hintOf(p)}</div>
          <div class="stacked"><label for="${id(p)}_units">Units</label><select id="${id(p)}_units">${options(UNITS, "Meters")}</select></div></div>`;
      case "date":
        return box(`${named(p)}<input type="datetime-local" id="${id(p)}"${described(p)}>${hintOf(p)}`);
      case "classifier":
      case "offers":
        return box(`${named(p)}<select id="${id(p)}"${described(p)}>${options(p.offers, p.default, p.required || p.default ? undefined : p.requiredWhen ? "Choose one" : "Automatic")}</select>${hintOf(p)}`);
      case "json":
        return box(`${named(p)}<textarea id="${id(p)}" rows="4" spellcheck="false" translate="no"${described(p)}>${h(remembered[p.name] || "")}</textarea>${hintOf(p)}`);
      default: {
        const number = how(p) === "number";
        return box(`${named(p)}<input type="text" id="${id(p)}"${number ? ' inputmode="decimal"' : ""} autocomplete="off" spellcheck="false"${described(p)}
          ${p.default && !usual(p) ? `placeholder="No limit"` : `value="${h(usual(p))}"`}>${hintOf(p)}`);
      }
    }
  }

  /** Draws a tool's questions into a box: what it cannot do without and what comes first in it, the rest under More options. */
  function draw(chosen, box, where) {
    tool = chosen;
    around = where;
    const mine = ++drawing;
    const first = starts(tool, around.layer);
    const asked = tool.parameters.filter(p => tool.task !== "CreateImageCollection" || p.name !== "imageCollection");

    // A tool with nothing it requires still has a beginning: its first layer, and what decides most of the answer.
    const chosenFirst = FRONT[tool.task] || null;
    let front = asked.filter(p => p.required || p === first).length;
    const shown = new Set(asked.filter(p => p.required || p === first).map(p => p.name));
    // A field that stands in for a number is asked where the number is, not in front of it.
    const beside = p => { const number = /Field$/.test(p.name) && asked.find(o => o.name === p.name.replace(/Field$/, "")); return !number || shown.has(number.name); };
    const open = chosenFirst ? chosenFirst.map(name => asked.find(p => p.name === name)) : asked.filter(p => {
      // What another answer makes needed comes forward when it does (settle), and waits under More options until then.
      if (p.requiredWhen) return false;
      if (p.required || p === first) return true;
      if (!beside(p)) return false;
      // A field is asked where its layer is: beside it, or with it under More options.
      if (p.of?.length && !p.of.some(o => shown.has(o))) return false;
      const near = front < 5 && how(p) !== "check" && how(p) !== "json" && how(p) !== "pairs" && !(isLayer(p) && !/^(input|in|nearLayer|elevation|destination|origin|candidate|summary|search)/.test(p.name));
      if (near) { front++; shown.add(p.name); }
      return near;
    });
    // A field, or the unit of a number, goes where the thing it belongs to is.
    const rest = asked.filter(p => !open.includes(p));
    for (const p of chosenFirst ? [] : [...rest]) {
      if (p.requiredWhen) continue;
      if ((/Units?$/.test(p.name) && open.some(o => p.name.replace(/Units?$/, "") === o.name)) || (p.type === "field" && p.of?.some(o => open.some(x => x.name === o && x.required)) && beside(p) && front < 7)) {
        open.splice(open.indexOf(asked[asked.indexOf(p) - 1]) + 1 || open.length, 0, p);
        rest.splice(rest.indexOf(p), 1);
      }
    }

    const also = tool.names ? tool.results.filter((r, n) => r.from && (n > 0 || r.kind === "value")) : [];
    const gridded = !tool.changes && tool.names && tool.results.some(r => r.kind === "raster") && !tool.parameters.some(p => /^outputCell[sS]ize$/.test(p.name));
    // Two places for each of those: where it is asked when it is needed, and where it waits.
    const spot = p => `<span hidden data-az-spot="${h(p.name)}"></span>`, home = p => `<span hidden data-az-home="${h(p.name)}"></span>`;
    const waits = asked.filter(p => p.requiredWhen);
    const placed = list => list.map(p => (p.requiredWhen ? (open.includes(p) ? spot(p) : home(p)) : "")
      + (p.requiredWhen && open.includes(p) ? "" : ask(p, p === first))
      + waits.filter(w => w.requiredWhen.parameter === p.name && !open.includes(w)).map(spot).join("")).join("");
    const kept = waits.filter(p => open.includes(p));
    box.innerHTML = `${placed(open)}
      ${also.length ? `<fieldset class="offered"><legend>Also make</legend>${also.map(r => `<label class="check"><input type="checkbox" data-az-also="${h(r.from)}"> <span>${h(r.label)}</span></label>`).join("")}</fieldset>` : ""}
      ${around.extent && !tool.changes && tool.parameters.some(isLayer) ? `<label class="check"><input type="checkbox" id="azExtent"> <span>Only what the map shows now</span></label>` : ""}
      ${rest.length || gridded ? `<details class="azmore"><summary>More options</summary>${placed(rest)}${kept.map(p => home(p) + ask(p, p === first)).join("")}
        ${gridded ? `<div class="stacked"><label for="azCell">Cell size of the result <span class="optional">(optional)</span></label>
          <input type="text" id="azCell" inputmode="decimal" autocomplete="off" aria-describedby="azCellHint">
          <span class="hint" id="azCellHint">In the image's own units. A larger cell is coarser and quicker.</span></div>` : ""}</details>` : ""}
      ${tool.changes ? `<p class="hint" id="azChanges">${tool.task === "DeleteImageCollection" ? "Moves the image collection itself to the recycle bin; no new layer is made."
        : "Changes the image itself; no new layer is made."}</p>` : ""}`;

    identify(box);
    refresh(box);
    const wants = tool.parameters.some(p => ["raster", "rasters", "rasterOrFeatures"].includes(p.type));
    if (wants && images === null) {
      around.images().then(found => { images = found; }, () => { images = []; }).then(() => { if (mine === drawing) relist(box); });
    }
    for (const select of box.querySelectorAll("[data-az-items]")) {
      around.items(select.dataset.azItems).then(found => {
        if (mine !== drawing) return;
        const p = tool.parameters.find(x => id(x) === select.id);
        select.innerHTML = options(found.map(i => ({ value: i.id, label: i.title, own: true })), "", found.length ? (p.required || p.requiredWhen ? "Choose an item" : "None")
          : p.required || p.requiredWhen ? "You have none in Content" : "None");
      }, () => { if (mine === drawing) select.innerHTML = `<option value="">Could not read Content</option>`; });
    }
  }

  /** The images arrived: every list that may name one is drawn again, and what was chosen stays chosen. */
  function relist(box) {
    for (const p of tool.parameters.filter(x => isLayer(x) && x.type !== "features" && x.type !== "featuresList")) {
      for (const select of box.querySelectorAll(`#${id(p)}, [data-az-list="${p.name}"]`)) {
        const was = select.value;
        select.innerHTML = layerOptions(p, was);
      }
    }
    refresh(box);
  }

  // ---------------------------------------------------------------------------------------------- fields

  const known = new Map();
  /** A layer's fields, or an image's: its attribute table's, and Value. */
  function fieldsOf(url) {
    if (!known.has(url)) {
      const path = new URL(url, location.href).pathname;
      known.set(url, /\/ImageServer$/.test(path)
        ? around.fetch(`${path}/rasterAttributeTable?f=json`).then(t => t.fields || [], () => [])
          .then(found => [{ name: "Value", type: "esriFieldTypeInteger" }, ...found.filter(f => !/^(value|oid|objectid)$/i.test(f.name))])
        : around.fetch(`${path}?f=json`).then(d => (d.fields || []).filter(f => !/OID|GlobalID|Geometry/.test(f.type || "")), () => []));
    }
    return known.get(url);
  }

  const rowsOf = (box, name) => [...box.querySelectorAll(`[data-az-row="${name}"]`)];
  const urlOf = (box, name) => {
    const p = tool.parameters.find(x => x.name === name);
    return (p && $(id(p))?.value) || box.querySelector(`[data-az-list="${name}"]`)?.value || "";
  };

  /** Asks what is needed now beside what made it so, and lets the rest wait under More options. */
  function settle(box) {
    for (const p of tool.parameters.filter(x => x.requiredWhen)) {
      const question = box.querySelector(`[data-az-param="${p.name}"]`);
      if (!question) continue;
      const now = needed(p);
      const place = box.querySelector(`[data-az-${now ? "spot" : "home"}="${p.name}"]`);
      // Not from under the reader's hands: moving what holds the focus drops it.
      if (place && place.nextElementSibling !== question && !question.contains(document.activeElement)) place.after(question);
      const word = question.querySelector("[data-az-mark]");
      if (word) word.hidden = now;
    }
    const more = box.querySelector(".azmore");
    if (more) more.hidden = ![...more.children].some(c => c.tagName !== "SUMMARY" && !c.hidden);
  }

  /** Fills what names a field, or a layer of the list above, from what is chosen now. */
  async function refresh(box) {
    const mine = drawing;
    settle(box);
    for (const holder of box.querySelectorAll("[data-az-of], [data-az-boxes]")) {
      const url = urlOf(box, holder.dataset.azOf || holder.dataset.azBoxes);
      if (holder.dataset.azFrom === url && holder.childElementCount) continue;
      holder.dataset.azFrom = url;
      const numbers = "azNumbers" in holder.dataset;
      const all = url ? await fieldsOf(url) : [];
      if (mine !== drawing || holder.dataset.azFrom !== url) return;
      const found = all.filter(f => !numbers || /Integer|Single|Double/.test(f.type || ""));
      if (holder.tagName === "SELECT") {
        const was = holder.value;
        const p = tool.parameters.find(x => id(x) === holder.id);
        holder.innerHTML = options(found.map(f => ({ value: f.name, label: f.alias || f.name, own: true })), was,
          !url ? "Layer first" : p && !p.required && !p.requiredWhen ? "None" : "Choose a field");
      } else {
        holder.innerHTML = found.map(f => `<label class="check"><input type="checkbox" data-az-one="${h(f.name)}"> <span translate="no">${h(f.alias || f.name)}</span></label>`).join("")
          || `<p class="hint">${url ? "This layer has no fields to choose." : "Layer first"}</p>`;
      }
    }
    const lists = [...box.querySelectorAll("[data-az-list]")];
    for (const select of box.querySelectorAll('[data-c="layer"], [data-c="selecting"]')) {
      // By the row of the list, not its number: taking an earlier row away must not turn a condition to another layer.
      const had = select.value || (select.dataset.azLost ? "" : lists[select.dataset.c === "selecting" ? 1 : 0]?.id || "");
      const still = lists.some(l => l.id === had);
      if (had && !still) select.dataset.azLost = "1";
      select.innerHTML = options(lists.map((l, n) => ({ value: l.id, label: l.value ? l.selectedOptions[0].textContent : `Layer ${n + 1}`, own: Boolean(l.value) })),
        still ? had : "", still ? undefined : "Choose a layer");
    }
    for (const row of rowsOf(box, "expressions")) {
      const relation = row.querySelector('[data-c="relation"]').value;
      row.querySelector('[data-c="where"]').hidden = relation !== "where";
      row.querySelector('[data-c="place"]').hidden = relation === "where";
      row.querySelector('[data-c="far"]').hidden = !/withinDistance/i.test(relation);
    }
  }

  /** A click or a change inside the questions; true when it was one of theirs. */
  function touched(target, box, event) {
    if (!tool || !box) return false;
    if (event === "change") {
      if (target.closest("[data-az-param], .azitem")) { refresh(box); return true; }
      return false;
    }
    if (target.dataset.azAdd) {
      const p = tool.parameters.find(x => x.name === target.dataset.azAdd);
      const holder = target.closest("fieldset").querySelector("[data-az-rows]");
      holder.insertAdjacentHTML("beforeend", rowFor(p, holder.children.length));
      identify(holder);
      refresh(box);
      holder.lastElementChild.querySelector("select").focus();
      return true;
    }
    if ("azRemove" in target.dataset) {
      const row = target.closest(".azitem");
      const beside = row.closest("fieldset.offered:not(.azcondition)")?.querySelector("[data-az-add]");
      const holder = row.parentElement;
      const p = tool.parameters.find(x => x.name === row.dataset.azRow);
      row.remove();
      renumber(p, holder);
      refresh(box);
      beside?.focus();
      return true;
    }
    return false;
  }

  // ---------------------------------------------------------------------------------------------- what is sent

  /** A sentence, or a label inside one, in the reader's language: said whole, since a label within an English sentence is not found. */
  const say = (text, ...values) => window.GraticulaI18n?.t ? GraticulaI18n.t(text, ...values) : text.replace(/\{(\d)\}/g, (_, n) => values[n]);

  /** Why the questions cannot be sent, and the control it is about. */
  class Unsent extends Error {
    constructor(text, field) { super(say(text)); this.field = field || null; }
  }

  /**
   * A number as it is typed: "1,5" and "1.5" are one and a half, and "1.000.000" and "1,250.5" are read by what groups in them.
   * "1,000" is a thousand to one reader and one to another, so it is asked about and not guessed (ux review 2026-12-29).
   */
  function typed(text, field) {
    const plain = text.replace(/[\s\u00A0\u202F]+(?=\d{3}(\D|$))/g, "");
    if (/^-?[1-9]\d{0,2}[.,]\d{3}$/.test(plain)) {
      throw new Unsent(say("{0} can be read two ways. Write {1} or {2}.", text, plain.replace(/[.,]/, ""), String(Number(plain.replace(",", ".")))), field);
    }
    if (/^-?[1-9]\d{0,2}([.,])\d{3}(\1\d{3})+$/.test(plain)) return Number(plain.replace(/[.,]/g, ""));
    const both = /^-?[1-9]\d{0,2}([.,])\d{3}(\1\d{3})*([.,])\d+$/.exec(plain);
    if (both && both[1] !== both[3]) return Number(plain.split(both[1]).join("").replace(both[3], "."));
    return Number(plain.replace(",", "."));
  }

  const numbered = (text, p, field, whole) => {
    const value = typed(text, field);
    if (!Number.isFinite(value) || (whole && !Number.isInteger(value))) {
      throw new Unsent(whole ? say("{0} is a whole number.", say(p.label)) : say("{0} is a number.", say(p.label)), field);
    }
    return value;
  };
  const words = (text, field) => text.split(/[,;]/).map(w => w.trim()).filter(Boolean).map((w, n, all) => {
    // A thousand written with a comma would be two values, the second of them "000".
    if (n && /^0\d\d$/.test(w)) throw new Unsent(say("{0} can be read two ways. Write {1} or {2}.", `${all[n - 1]},${w}`, all[n - 1] + w, `${all[n - 1]}; ${Number(w)}`), field);
    return /^-?\d+(\.\d+)?$/.test(w) ? typed(w, field) : w;
  });

  /** One parameter's value as the service documents it, or null when nothing was said. */
  async function said(p, box) {
    const field = $(id(p));
    const text = (field?.value || "").trim();
    const must = needed(p);
    const need = message => { if (must) throw new Unsent(message, field || box.querySelector(`[data-az-param="${p.name}"] :is(select, input)`)); return null; };
    const missing = say("Fill in: {0}.", say(p.label));
    // What is usual and was left as it was is the server's to fill in, as when nothing is sent.
    if (!must && text && !p.offers && text === usual(p)) return null;

    switch (how(p)) {
      case "layer": return text ? { url: text } : need(missing);
      case "layers": {
        const chosen = rowsOf(box, p.name).map(r => r.querySelector("select").value).filter(Boolean).map(url => ({ url }));
        return chosen.length ? chosen : need(missing);
      }
      case "item": return text ? { itemId: text } : need(missing);
      case "fields": {
        const chosen = [...box.querySelectorAll(`[data-az-param="${p.name}"] [data-az-one]:checked`)].map(b => b.dataset.azOne);
        return chosen.length ? chosen : need(missing);
      }
      case "summary": {
        const chosen = [...box.querySelectorAll(`[data-az-param="${p.name}"] [data-az-one]:checked`)].map(b => `${b.dataset.azOne} ${field.value}`);
        // The service requires the parameter and takes an empty list for it: features are counted either way.
        return chosen.length || p.required ? chosen : null;
      }
      case "checks": {
        const chosen = [...box.querySelectorAll(`[data-az-param="${p.name}"] [data-az-check]:checked`)].map(b => b.dataset.azCheck);
        return chosen.length ? chosen : need(missing);
      }
      case "variables": {
        const chosen = rowsOf(box, p.name).map(r => ({ row: r, field: r.querySelector('[data-c="field"]').value })).filter(r => r.field).map(({ row, field: name }) => ({
          field: name, reverseVariable: row.querySelector('[data-c="reverse"]').checked,
          weight: numbered(row.querySelector('[data-c="weight"]').value.trim() || "1", { label: "A weight" }, row.querySelector('[data-c="weight"]')),
        }));
        const twice = chosen.findIndex((one, n) => chosen.some((o, m) => m < n && o.field === one.field));
        if (twice > 0) {
          throw new Unsent("Choose each field once.", rowsOf(box, p.name).map(r => r.querySelector('[data-c="field"]')).filter(s => s.value)[twice]);
        }
        return chosen.length > 1 ? chosen : need("Choose two or more fields.");
      }
      case "pairs": {
        const names = p.name === "matchFields" ? ["Point Fields", "Comparison Fields"] : ["referenceField", "candidateField"];
        const chosen = rowsOf(box, p.name).map(r => [r.querySelector('[data-c="a"]').value, r.querySelector('[data-c="b"]').value])
          .filter(([a, b]) => a && b).map(([a, b]) => ({ [names[0]]: a, [names[1]]: b }));
        return chosen.length ? chosen : need(missing);
      }
      case "conditions": {
        const lists = [...box.querySelectorAll("[data-az-list]")].filter(l => l.value);
        const which = select => {
          const at = lists.findIndex(l => l.id === select.value);
          if (at < 0) throw new Unsent("Choose a layer.", $(select.value) || select);
          return at;
        };
        return rowsOf(box, p.name).map((row, n) => {
          const part = name => row.querySelector(`[data-c="${name}"]`);
          const relation = part("relation").value;
          const one = { operator: n ? part("operator").value : "", layer: which(part("layer")) };
          if (relation === "where") {
            if (!part("where").value.trim()) throw new Unsent("Write the condition on values.", part("where"));
            return { ...one, where: part("where").value.trim() };
          }
          const far = /withinDistance/i.test(relation)
            ? { distance: numbered(part("distance").value.trim() || "x", { label: "Distance" }, part("distance")), units: part("units").value } : {};
          return { ...one, selectingLayer: which(part("selecting")), spatialRel: relation, ...far };
        });
      }
      case "samples": {
        if (!text) return need(missing);
        const [name, value] = [$(`${id(p)}_name`), $(`${id(p)}_value`)];
        if (!value.value) throw new Unsent("Choose the field of class numbers.", value);
        const path = new URL(text, location.href).pathname;
        const asked = [...new Set([value.value, name.value].filter(Boolean))].map(encodeURIComponent).join(",");
        const found = await around.fetch(`${path}/query?where=1%3D1&outFields=${asked}&outSR=4326&resultRecordCount=2000&f=json`);
        return { geometryType: "esriGeometryPolygon", spatialReference: { wkid: 4326 },
          fields: [{ name: "Classname", type: "esriFieldTypeString" }, { name: "Classvalue", type: "esriFieldTypeInteger" }],
          features: (found.features || []).map(f => ({ geometry: f.geometry,
            attributes: { Classvalue: f.attributes[value.value], Classname: String(f.attributes[name.value || value.value]) } })) };
      }
      case "check": return String(field.checked);
      case "distance": return text ? { distance: numbered(text, p, field), units: $(`${id(p)}_units`).value } : need(missing);
      case "date": return text ? Date.parse(`${text}Z`) : need(missing);
      case "classifier": return { method: text };
      case "list": return text ? words(text, field) : need(missing);
      case "range": {
        if (!text) return need(missing);
        const both = words(text, field);
        if (both.length !== 2 || both.some(n => typeof n !== "number")) throw new Unsent(say("{0} is two numbers, such as 0, 100.", say(p.label)), field);
        return { min: both[0], max: both[1] };
      }
      case "pair": {
        if (!text) return need(missing);
        const both = words(text, field);
        if (!both.length || both.length > 2 || both.some(n => typeof n !== "number")) throw new Unsent(say("{0} is one or two numbers, such as 256, 256.", say(p.label)), field);
        return { x: both[0], y: both[1] ?? both[0] };
      }
      case "json": {
        if (!text) return need(missing);
        if (/^[0-9a-f]{32}$/i.test(text)) return { itemId: text };
        try { return JSON.parse(text); } catch { throw new Unsent(say("{0}: this is not valid JSON.", say(p.label)), field); }
      }
      case "number": return text ? String(numbered(text, p, field, p.type === "integer")) : need(missing);
      default: return text || need(missing);
    }
  }

  /** The run's parameters. Throws an Unsent that says what is lacking. */
  async function form(name, box) {
    const sent = new FormData();
    sent.set("f", "json");
    for (const p of tool.parameters) {
      if (tool.task === "CreateImageCollection" && p.name === "imageCollection") continue;
      const value = await said(p, box);
      if (value !== null) sent.set(p.name, typeof value === "string" ? value : JSON.stringify(value));
    }
    if (tool.names) {
      const [first] = tool.results;
      const named = { serviceProperties: { name } };
      const asText = kind => kind === "file" ? name : JSON.stringify(named);
      if (tool.task === "CreateImageCollection") sent.set("imageCollection", JSON.stringify(named));
      else if (first.kind !== "value") sent.set(first.from || "outputName", asText(first.kind));
      for (const [n, one] of [...box.querySelectorAll("[data-az-also]:checked")].entries()) {
        const kind = tool.results.find(r => r.from === one.dataset.azAlso).kind;
        const beside = `${name.slice(0, 36)}_${n + 2}`;
        sent.set(one.dataset.azAlso, kind === "file" ? beside : JSON.stringify({ serviceProperties: { name: beside } }));
      }
    }
    const context = {};
    if ($("azExtent")?.checked) context.extent = around.extent();
    const cell = ($("azCell")?.value || "").trim();
    if (cell) context.cellSize = numbered(cell, { label: "Cell size" }, $("azCell"));
    if (Object.keys(context).length) sent.set("context", JSON.stringify(context));
    return sent;
  }

  /** Keeps what a training answered, for the tool that uses it. */
  function remember(result, value) {
    const text = typeof value === "string" ? value : JSON.stringify(value);
    if (result === "output_Classifier_Definition") remembered.inputClassifierDefinition = text;
    if (result === "outputRegressionDefinitionFile") remembered.inputRegressionDefinition = text;
  }

  /** The parameters' words, for a refusal the server words in their names. */
  const labels = chosen => Object.fromEntries((chosen.parameters || []).map(p => [p.name, p.label]));

  /**
   * What the server says of a run, by the names of its parameters: the refusals a reader can bring about from the form. The others
   * are about data or a server's set-up, and are shown as the server words them.
   */
  const REFUSALS = [
    "{0} is required.", "{0} is needed.", "{0} needs {1}.", "With {0}, {1} is needed.", "{0} must be smaller than {1}.", "{0} is greater than {1}.",
    "{0} is required when {1} has more than one point.", "{0} is required when {1} is {2}.", "{0} and {1} must name the same routes.",
    "{0} is a number; '{1}' was sent.", "{0} is a whole number; {1} was sent.", "{0} is at least {1}; {2} was sent.", "{0} is at most {1}; {2} was sent.",
    "{0} is at least {1} and at most {2}; {3} was sent.", "{0} has no features with a shape.", "{0} has no cells with a value in the extent.",
    "{0} is not a multidimensional image: its images have no variable and no dimensions.", "{0} holds fractions; classes are whole numbers.",
    "{0} holds fractions; zones are whole numbers.", "{0} holds negative values; a density needs counts of zero or more.",
    "{0} is zero everywhere, so there is no density.", "{0} makes too many bins for this extent; give a larger one.",
    "{0} is smaller than a cell; give a longer one or a smaller cell size.", "{0} is smaller than a cell; give a larger one or a smaller cell size.",
    "No point lies inside {0}.", "Nothing was found within {0}.", "Every feature is in one place; give {0}.",
    "The cell size makes too many cells for this extent; give a larger one.",
  ];

  /**
   * A refusal of the server's for the reader: whole in their language where it is one of those above, else whole as the server worded it,
   * with the form's words for its parameters — never half of each (ux review 2026-12-29).
   */
  function refusal(message, names) {
    const text = String(message || "");
    for (const sentence of REFUSALS) {
      const found = new RegExp(`^${sentence.replace(/[.*+?^$()|[\]\\]/g, "\\$&").replace(/\{\d\}/g, "([\\w.,-]+)")}$`).exec(text);
      if (found) return { text: say(sentence, ...found.slice(1).map(v => names[v] ? say(names[v]) : v)), known: true };
    }
    const read = Object.entries(names).reduce((said, [name, label]) => said.replace(new RegExp(`\\b${name}\\b`, "g"), label), text);
    return { text: read, known: (window.GraticulaI18n?.lang || "en") === "en" };
  }

  /**
   * The control of the parameter a refusal of the server's is about, or null: the first it names. After "With X" it is the second,
   * the one that X needs.
   */
  function fieldOf(message, box) {
    const named = (tool?.parameters || []).map(x => ({ x, at: (message || "").search(new RegExp(`\\b${x.name}\\b`)) })).filter(f => f.at >= 0)
      .sort((a, b) => a.at - b.at).map(f => f.x);
    const p = (/^With /.test(message || "") && named[1]) || named[0];
    return p ? $(id(p)) || box?.querySelector(`[data-az-param="${p.name}"] :is(select, input, textarea)`) || null : null;
  }

  window.GraticulaAnalysisForms = { CATEGORIES, load, suits, draw, touched, form, labels, remember, refusal, fieldOf, typed, Unsent, how };
})();
