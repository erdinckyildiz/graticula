/*
  Tracing a utility or trace network — ADR-370 §5.4. The logic of Map Viewer's Trace tool: what a network's description
  says, what a trace asks the server, and what its answer means. No page state and no fetch, so tests/studio-js runs it
  headless; webmap-trace.js is the page's half.

  A network is read from its layer's data element, as developers.arcgis.com/rest/services-reference/enterprise/
  query-data-elements describes it, so another server's network is read the same way as this one's.
*/
(function (root) {
  "use strict";

  const list = v => (Array.isArray(v) ? v : []);

  /** The traces, in the order they are offered. `net` names the kind of network that has it, when not both. */
  const TYPES = ["connected", "subnetwork", "subnetworkController", "upstream", "downstream", "loops", "shortestPath", "isolation"];
  const TRACE_ONLY = ["connected", "upstream", "downstream", "shortestPath"];
  /** The traces that follow a tier's subnetworks, so that a tier has to be chosen. */
  const TIERED = new Set(["subnetwork", "subnetworkController", "upstream", "downstream", "isolation"]);
  const OPERATORS = ["equal", "notEqual", "greaterThan", "greaterThanEqual", "lessThan", "lessThanEqual"];
  const FUNCTIONS = ["add", "average", "count", "min", "max"];

  const SYSTEM = new Set(["esriUNAUTSourceID", "esriUNAUTTerminalID", "esriUNAUTIsSubnetworkController", "esriUNAUTTierRank", "esriUNAUTTierName",
    "esriUNAUTPositionFrom", "esriUNAUTPositionTo", "esriUNAUTFlowDirection"]);

  /** A network as the tool needs it: its classes by number, its tiers, its terminals, its attributes and its categories. */
  function read(element, trace) {
    const sources = new Map(), tiers = [], terminals = new Map();
    for (const c of list(element.terminalConfigurations)) {
      terminals.set(c.terminalConfigurationId, list(c.terminals).map(t => ({ id: t.terminalId, name: t.terminalName, upstream: !!t.isUpstreamTerminal })));
    }
    for (const domain of list(element.domainNetworks)) {
      const add = (s, edge) => {
        const usage = String(s.utilityNetworkFeatureClassUsageType || s.networkFeatureClassUsageType || "").replace("esriUNFCUT", "");
        const groups = new Map(list(s.assetGroups).map(g => [g.assetGroupCode, { name: g.assetGroupName, types: new Map(list(g.assetTypes).map(t => [t.assetTypeCode,
          { name: t.assetTypeName, terminals: terminals.get(t.terminalConfigurationId) || [] }])) }]));
        sources.set(s.sourceId, { id: s.sourceId, layer: s.layerId, edge, usage, shape: s.usesGeometry !== false, typeField: s.assetTypeFieldName || "", groups,
          // Nothing flows in a structure or a container, and the server writes the lines of subnetworks: none of them is a place to start from.
          starts: s.usesGeometry !== false && !domain.isStructureNetwork && !/Assembly|SubnetLine/.test(usage) });
      };
      for (const s of list(domain.junctionSources)) add(s, false);
      for (const s of list(domain.edgeSources)) add(s, true);
      for (const t of list(domain.tiers)) tiers.push({ name: t.name, rank: t.rank, domain: domain.domainNetworkName, domainAlias: domain.domainNetworkAliasName || domain.domainNetworkName,
        how: t.updateSubnetworkTraceConfiguration || {},
        controllers: new Set(list(t.validSubnetworkControllers).flatMap(g => list(g.assetTypes).map(a => `${g.assetGroupCode}/${a.assetTypeCode}`))) });
    }
    return {
      name: element.name || "", trace: !!trace, sources, tiers: tiers.sort((a, b) => a.rank - b.rank),
      attributes: list(element.networkAttributes).filter(a => !SYSTEM.has(a.usageType)).map(a => a.name),
      categories: list(element.categories).map(c => c.name),
      // Where each attribute is read from, for the names its values have there.
      fields: new Map(list(element.networkAttributes).map(a => [a.name, list(a.assignments).map(x => ({ layer: x.layerId, field: (x.evaluator || {}).fieldName })).filter(x => x.field)])),
      types: trace ? TRACE_ONLY : tiers.length ? TYPES : TYPES.filter(t => !["subnetwork", "subnetworkController"].includes(t)),
    };
  }

  const typeOf = (net, source, group, type) => {
    const g = net.sources.get(source)?.groups.get(Number(group) || 0);
    return { group: g?.name || "", type: g?.types.get(Number(type) || 0)?.name || "", terminals: g?.types.get(Number(type) || 0)?.terminals || [] };
  };

  /** A group and a type in one name, or nothing where the layer names neither. */
  const kindName = of => (of.group && of.type && of.type !== of.group && of.type !== "Unknown" ? `${of.group}: ${of.type}` : of.group || of.type || "");

  /** The names an attribute's values have in the layers it is read from: `fieldsOf` answers a layer's fields. */
  function valueNames(net, name, fieldsOf) {
    const names = new Map();
    for (const { layer, field } of net.fields.get(name) || []) {
      const domain = (list(fieldsOf(layer)).find(f => f.name.toLowerCase() === field.toLowerCase()) || {}).domain;
      for (const v of list(domain && domain.codedValues)) if (Number.isFinite(Number(v.code)) && !names.has(Number(v.code))) names.set(Number(v.code), v.name);
    }
    return names;
  }

  /** The first condition or total that is not finished: which list, its place, the part that is empty, and the sentence. */
  function unfinished(choice) {
    const at = (all, test) => list(all).findIndex(test), empty = v => String(v ?? "").trim() === "";
    let i = at(choice.conditions, c => !c.name);
    if (i >= 0) return { focus: `wmtr-cn-${i}`, say: "Choose an attribute for condition {0}.", n: i + 1 };
    i = at(choice.conditions, c => empty(c.value));
    if (i >= 0) return { focus: `wmtr-cv-${i}`, say: "Enter a value for condition {0}.", n: i + 1 };
    i = at(choice.functions, f => !f.name);
    return i >= 0 ? { focus: `wmtr-fn-${i}`, say: "Choose an attribute for total {0}.", n: i + 1 } : null;
  }

  /** Whether a trace needs a tier: the ones that follow subnetworks, where the network has any. */
  const tiered = (net, type) => !net.trace && net.tiers.length > 0 && TIERED.has(type);

  /**
   * A trace's configuration from the tool's choices. A tier brings its own: what stops a subnetwork of it, its containers
   * and its propagators are the tier's, so a trace stops where the subnetwork does without being told.
   */
  function configuration(net, choice) {
    const tier = tiered(net, choice.type) ? net.tiers.find(t => t.name === choice.tier) || net.tiers[0] : null;
    const { functions, updateSubnetworkOnStructures, ...own } = tier ? tier.how : {};
    const how = { ...own, includeContainers: !!choice.containers, includeContent: !!choice.content, includeStructures: !!choice.structures,
      includeBarriers: choice.barriers !== false, validateConsistency: choice.consistent !== false, ignoreBarriersAtStartingPoints: !!choice.pastStart };
    if (tier) { how.domainNetworkName = tier.domain; how.tierName = tier.name; }
    if (choice.type === "shortestPath") how.shortestPathNetworkAttributeName = choice.cost || "Shape length";
    if (choice.type === "isolation") {
      how.includeIsolated = !!choice.isolated;
      how.filterBarriers = choice.category ? [{ name: choice.category, type: "category", operator: "equal", value: choice.category, combineUsingOr: false, isSpecificValue: true }] : [];
    }
    const said = list(choice.conditions).filter(c => c.name && String(c.value ?? "").trim() !== "" && Number.isFinite(Number(c.value)))
      .map(c => ({ name: c.name, type: "networkAttribute", operator: c.operator || "equal", value: Number(c.value), combineUsingOr: true, isSpecificValue: true }));
    if (said.length) {
      // Any one of them stops the trace, or the tier's own do. The server joins a run of "or" into a group and wants every
      // group to hold, so each of the tier's groups gets ours: (A and B) or C is (A or C) and (B or C).
      const groups = [[]];
      list(how.conditionBarriers).forEach((c, i, all) => { groups[groups.length - 1].push(c); if (!c.combineUsingOr && i < all.length - 1) groups.push([]); });
      how.conditionBarriers = groups.flatMap(g => [...g, ...said].map((c, i, all) => ({ ...c, combineUsingOr: i < all.length - 1 })));
    }
    how.functions = list(choice.functions).filter(f => f.name && f.type).map(f => ({ functionType: f.type, networkAttributeName: f.name, conditions: [] }));
    return how;
  }

  /** The places a trace starts at, stops at and is stopped by, as the server reads them. */
  function locations(places) {
    return places.map(p => ({ traceLocationType: p.kind, globalId: p.globalId, ...(p.edge ? { percentAlong: p.along } : p.terminal ? { terminalId: p.terminal } : {}) }));
  }

  /** What stops a trace from being run, as a sentence of the tool's; null when nothing does. */
  function missing(choice, places) {
    const starts = places.filter(p => p.kind === "startingPoint").length;
    if (choice.type === "shortestPath") return starts < 2 ? "Add two starting points: the path is found between them." : null;
    return starts < 1 ? "Add a starting point first." : null;
  }

  /** The elements of a result, counted: by class, and in it by group and type, the most first. A feature is counted once. */
  function counted(net, elements) {
    const seen = new Set(), by = new Map();
    for (const e of list(elements)) {
      const id = `${e.networkSourceId}/${String(e.globalId).toLowerCase()}`;
      if (seen.has(id) || !net.sources.has(e.networkSourceId)) continue;
      seen.add(id);
      const source = by.get(e.networkSourceId) || { source: e.networkSourceId, count: 0, kinds: new Map(), ids: [] };
      by.set(e.networkSourceId, source);
      source.count++;
      source.ids.push(e.objectId);
      const of = typeOf(net, e.networkSourceId, e.assetGroupCode, e.assetTypeCode);
      const name = kindName(of);
      source.kinds.set(name, (source.kinds.get(name) || 0) + 1);
    }
    return { total: seen.size, sources: [...by.values()].map(s => ({ ...s, kinds: [...s.kinds].sort((a, b) => b[1] - a[1]) })).sort((a, b) => b.count - a.count) };
  }

  /** The nearest place on a line's parts to a point: how far along the whole it is, 0 to 1, how far away, and where. */
  function along(paths, x, y) {
    let total = 0, best = null;
    for (const path of list(paths)) {
      for (let i = 1; i < path.length; i++) {
        const [ax, ay] = path[i - 1], [bx, by] = path[i], dx = bx - ax, dy = by - ay, size = Math.hypot(dx, dy);
        const t = size ? Math.max(0, Math.min(1, ((x - ax) * dx + (y - ay) * dy) / (size * size))) : 0;
        const px = ax + t * dx, py = ay + t * dy, away = Math.hypot(x - px, y - py);
        if (!best || away < best.away) best = { away, at: total + t * size, x: px, y: py };
        total += size;
      }
    }
    return best && { along: total ? best.at / total : 0, away: best.away, x: best.x, y: best.y };
  }

  const pure = { TYPES, OPERATORS, FUNCTIONS, read, typeOf, kindName, valueNames, unfinished, tiered, configuration, locations, missing, counted, along };
  if (typeof module === "object" && module.exports) module.exports = pure; else root.GraticulaTrace = pure;
})(typeof window === "object" ? window : globalThis);
