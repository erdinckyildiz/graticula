/*
  The utility or trace network of a hosted feature service — ADR-370 §5.10. Two things in one file:

  1. Settings › Feature layer › Network: whether the service has a network, and the way into it.
  2. The Network dialog: whether the network is validated and what is wrong in it, its subnetworks, and its set-up, by a
     form or from a network that ArcGIS described.

  Everything but the set-up goes through `UtilityNetworkServer` or `TraceNetworkServer`, the doors ArcGIS Pro uses. The
  set-up is one JSON description, which the form edits in place: what the form does not show of an imported network
  stays as it was.

  Its own file, and every name in it starts with `unt`: Studio's classic scripts share one namespace. It uses console.js's
  `$`, `h`, `api`, `num`, `serviceItem`, `serviceDoc` and `askServerConfirm`, and trace-core.js to read a network.
*/
(function (root) {
  "use strict";

  const untList = v => (Array.isArray(v) ? v : []);

  // ------------------------------------------------------------------------------------------------------- the pure half

  /** What a layer may be in a network, by what it holds. A trace network has lines and junctions only. */
  function untRoles(layer, trace) {
    const shape = layer.geometryType || "";
    if (/Polyline/.test(shape)) return trace ? ["line"] : ["line", "structureLine"];
    if (/Point$/.test(shape) && !/Multi/.test(shape)) return trace ? ["junction"] : ["device", "junction", "assembly", "structureJunction"];
    if (/Polygon/.test(shape)) return trace ? [] : ["structureBoundary"];
    return layer.table && !trace ? ["junctionObject", "edgeObject", "structureJunctionObject", "structureEdgeObject"] : [];
  }

  const untIsEdge = usage => usage === "line" || usage === "edgeObject";
  const untIsJunction = usage => ["device", "junction", "junctionObject"].includes(usage);
  const untIsStructure = usage => /^structure/.test(usage || "");

  /** A network with nothing in it. */
  const untNew = (name, trace, tolerance = 0.001) => ({ name, trace: !!trace, tolerance, domainNetworks: [{ id: 1, name: "Network", structure: false, sink: false }],
    sources: [], attributes: [], terminalConfigurations: [], tiers: [], rules: [] });

  const untNext = (all, least) => Math.max(least - 1, ...all) + 1;
  /** A small number as a number field takes it: 0.00000001, not 1e-8, and with a dot in every language. i18n.js writes "en-US" in the reader's own style, and leaves "en-GB" alone. */
  const untPlain = v => (Number.isFinite(Number(v)) && String(v ?? "") !== "" ? Number(v).toLocaleString("en-GB", { useGrouping: false, maximumFractionDigits: 20 }) : String(v ?? ""));
  const untSame = (a, b) => String(a || "").toLowerCase() === String(b || "").toLowerCase();

  /**
   * What a description lost when a layer left it, or changed its role: by layer, its last state, its state in each role, and the
   * rules. Stepping through the roles with an arrow key passes "Not in the network", and must cost nothing (ux 2026-12-28, C1).
   */
  const untKept = new WeakMap();
  function untKeptOf(def, layerId) {
    if (!untKept.has(def)) untKept.set(def, new Map());
    const all = untKept.get(def);
    if (!all.has(layerId)) all.set(layerId, { roles: new Map(), last: null, fields: [], rules: [] });
    return all.get(layerId);
  }
  const untSidesOf = r => [r.from, r.to, r.via].filter(Boolean).map(s => s.sourceId);

  /** The layers a description had and has no more, each with how many rules went with it. */
  function untGone(def) {
    return [...(untKept.get(def) || [])].filter(([id, k]) => k.last && !def.sources.some(s => s.layerId === id)).map(([layerId, k]) => ({ layerId, rules: k.rules.length }));
  }

  /** How many rules did not come back with a layer, because they named terminals that were gone. */
  const untLost = (def, layerId) => untKept.get(def)?.get(layerId)?.lost || 0;

  /** Puts a layer that left back: its kinds, what the attributes read from it, and the rules whose other sides are there. */
  function untBringBack(def, layerId) {
    const kept = untKept.get(def)?.get(layerId);
    if (!kept?.last) return null;
    const one = { ...kept.last };
    def.sources.push(one);
    for (const { id, field } of kept.fields) { const a = def.attributes.find(x => x.id === id); if (a) a.fields = [...untList(a.fields).filter(f => f.sourceId !== one.sourceId), field]; }
    const sources = new Map(def.sources.map(s => [s.sourceId, s]));
    for (const r of kept.rules) {
      const lacks = untSidesOf(r).find(id => !sources.has(id));
      if (lacks === undefined) def.rules.push(r);
      else for (const other of untKept.get(def).values()) if (other !== kept && other.last?.sourceId === lacks) { other.rules.push(r); break; }
    }
    kept.last = null;
    kept.fields = kept.rules = [];
    // A set of terminals may have been removed while the layer was away.
    const sets = new Set(untList(def.terminalConfigurations).map(c => c.id));
    for (const { of } of untKindsOf(one)) if (of.terminalConfigurationId && !sets.has(of.terminalConfigurationId)) of.terminalConfigurationId = 0;
    kept.lost = untFitRules(def);
    return one;
  }

  /** Gives a layer a role, or takes it out of the network. `fields` are the layer's, for the ones a network's layers usually have. */
  function untPut(def, layerId, usage, fields) {
    const at = def.sources.findIndex(s => s.layerId === layerId);
    let was = def.sources[at];
    def.rules = untList(def.rules);
    if (!usage) {
      if (!was) return null;
      const kept = untKeptOf(def, layerId);
      if (was.usage) kept.roles.set(`${def.trace}/${was.usage}`, { ...was });
      def.sources.splice(at, 1);
      kept.last = was;
      kept.fields = def.attributes.flatMap(a => untList(a.fields).filter(f => f.sourceId === was.sourceId).map(field => ({ id: a.id, field })));
      kept.rules = def.rules.filter(r => untSidesOf(r).includes(was.sourceId));
      for (const a of def.attributes) a.fields = untList(a.fields).filter(f => f.sourceId !== was.sourceId);
      def.rules = def.rules.filter(r => !untSidesOf(r).includes(was.sourceId));
      untDomains(def);
      return null;
    }
    was ||= untBringBack(def, layerId);
    const has = name => untList(fields).find(f => untSame(f.name, name))?.name;
    const taken = [...def.sources, ...[...(untKept.get(def)?.values() || [])].map(k => k.last).filter(Boolean)].map(s => s.sourceId);
    const one = was || { sourceId: untNext(taken, 3), layerId, groups: [{ code: 0, name: "", types: [{ code: 0, name: "", categories: [], role: "none" }] }] };
    if (!was) {
      def.sources.push(one);
      if (has("assetgroup")) one.groupField = has("assetgroup");
      if (has("assettype")) one.typeField = has("assettype");
    }
    if (one.usage !== usage) {
      const kept = untKeptOf(def, layerId);
      if (one.usage) kept.roles.set(`${def.trace}/${one.usage}`, { ...one });
      const before = kept.roles.get(`${def.trace}/${usage}`);
      one.usage = usage;
      delete one.pathField; delete one.fromTerminalField; delete one.toTerminalField; delete one.flowField;
      if ((usage === "device" || usage === "junctionObject") && has("terminalconfiguration")) one.pathField = has("terminalconfiguration");
      if (usage === "line" && !def.trace) { if (has("fromdeviceterminal")) one.fromTerminalField = has("fromdeviceterminal"); if (has("todeviceterminal")) one.toTerminalField = has("todeviceterminal"); }
      if (usage === "line" && def.trace && has("flowdirection")) one.flowField = has("flowdirection");
      if (untIsStructure(usage) || def.trace) delete one.subnetworkField; else one.subnetworkField = "subnetworkname";
      if (!def.trace) one.connectedField = "isconnected"; else delete one.connectedField;
      one.domainNetworkId = 0;
      // What was chosen for this role before is chosen again.
      if (before) for (const k of ["pathField", "fromTerminalField", "toTerminalField", "flowField", "subnetworkField", "connectedField", "domainNetworkId"]) if (before[k] !== undefined) one[k] = before[k]; else delete one[k];
    }
    untDomains(def);
    return one;
  }

  /** Keeps the structure network in step with whether any layer is a structure, and every layer in a domain it may be in. */
  /** The structure network of a description that has none now, for when a structure layer comes back. */
  const untStructures = new WeakMap();
  function untDomains(def) {
    const needs = def.sources.some(s => untIsStructure(s.usage));
    let structure = def.domainNetworks.find(d => d.structure);
    if (needs && !structure) {
      structure = untStructures.get(def) || { id: 0, name: "Structure", structure: true, sink: false };
      if (!structure.id || def.domainNetworks.some(d => d.id === structure.id)) structure.id = untNext(def.domainNetworks.map(d => d.id), 1);
      def.domainNetworks.push(structure);
    } else if (!needs && structure && !def.sources.some(s => s.domainNetworkId === structure.id)) {
      untStructures.set(def, structure);
      def.domainNetworks = def.domainNetworks.filter(d => d !== structure);
    }
    const flows = def.domainNetworks.filter(d => !d.structure);
    for (const s of def.sources) {
      if (untIsStructure(s.usage)) s.domainNetworkId = structure.id;
      else if (!flows.some(d => d.id === s.domainNetworkId)) s.domainNetworkId = flows[0].id;
    }
  }

  /**
   * The kinds of a layer: every group and type its rows hold and its value lists name, each as it was set up before where
   * it was. `names` are the value lists: `group` by group code, `type` by group code and type code.
   */
  function untKinds(source, rows, names) {
    const before = new Map(untList(source.groups).map(g => [g.code, { ...g, types: new Map(untList(g.types).map(t => [t.code, t])) }]));
    const found = new Map();
    const add = (group, type) => { if (!found.has(group)) found.set(group, new Set()); if (type !== null) found.get(group).add(type); };
    const whole = v => (Number.isInteger(Number(v)) && v !== null && v !== "" ? Number(v) : null);
    for (const r of rows) add(source.groupField ? whole(r.group) ?? 0 : 0, source.typeField ? whole(r.type) ?? 0 : 0);
    for (const g of source.groupField ? Object.keys(names.group || {}).map(Number) : [0]) {
      if (source.typeField) for (const t of Object.keys((names.type || {})[g] || (names.type || {})["*"] || {}).map(Number)) add(g, t);
      if (!found.has(g)) add(g, source.typeField ? null : 0);
    }
    return [...found].sort((a, b) => a[0] - b[0]).map(([code, types]) => {
      const was = before.get(code);
      return {
        code, name: names.group?.[code] || was?.name || "",
        types: [...(types.size ? types : [0])].sort((a, b) => a - b).map(t => {
          const old = was?.types.get(t);
          return { categories: [], role: "none", ...old, code: t, name: (names.type?.[code] || names.type?.["*"] || {})[t] || old?.name || "" };
        }),
      };
    });
  }

  /** A kind's name for people: "Switch: Three phase", or its codes where it has no names. */
  function untKindName(source, group, type) {
    const g = untList(source?.groups).find(x => x.code === group), t = untList(g?.types).find(x => x.code === type);
    const a = g?.name || (source?.groupField ? String(group) : ""), b = t?.name || (source?.typeField ? String(type) : "");
    return a && b && a !== b ? `${a}: ${b}` : a || b;
  }

  /** Every kind of a layer, flat. */
  const untKindsOf = source => untList(source?.groups).flatMap(g => untList(g.types).map(t => ({ group: g.code, type: t.code, of: t, name: untKindName(source, g.code, t.code) })));

  /** Whether something is wanted by what was typed: every word of it, in any case. */
  function untMatches(text, sought) {
    const all = String(text).toLowerCase();
    return String(sought || "").toLowerCase().split(/\s+/).every(w => all.includes(w));
  }

  /**
   * Brings the rules in step with the terminals their kinds have now, and says how many were dropped: a rule that names a
   * terminal its kind no longer has allows nothing. A rule from when the kind had one terminal is about every terminal.
   */
  function untFitRules(def) {
    const kinds = new Map(def.sources.flatMap(s => untKindsOf(s).map(k => [`${s.sourceId}/${k.group}/${k.type}`, k.of])));
    const sets = new Map(untList(def.terminalConfigurations).map(c => [c.id, new Set(c.terminals.map(t => t.id))]));
    const before = untList(def.rules).length;
    def.rules = untList(def.rules).filter(r => ["containment", "attachment"].includes(r.kind) || [r.from, r.to, r.via].every(side => {
      const of = side && kinds.get(`${side.sourceId}/${side.group}/${side.type}`), set = of && sets.get(of.terminalConfigurationId);
      if (!of || !side.terminal || (set ? set.has(side.terminal) : side.terminal === 1)) return true;
      if (side.terminal !== 1) return false;
      side.terminal = 0;
      return true;
    }));
    return before - def.rules.length;
  }

  /** Takes a set of terminals away: how many kinds had it, and how many rules went with it. `dry` only counts. */
  function untTakeSet(def, i, dry) {
    const d = dry ? JSON.parse(JSON.stringify(def)) : def, [set] = d.terminalConfigurations.splice(i, 1);
    const kinds = d.sources.flatMap(untKindsOf).filter(k => set.id > 0 && k.of.terminalConfigurationId === set.id);
    for (const k of kinds) k.of.terminalConfigurationId = 0;
    return { kinds: kinds.length, rules: untFitRules(d) };
  }

  /** Everything in the tiers that names a network attribute: `x[key]` is the name, `list` and `x` where it is kept. */
  function untNaming(def, name) {
    const found = [];
    const walk = (at, tier) => {
      if (Array.isArray(at)) {
        for (const x of at) {
          if (x && typeof x === "object" && untSame(x.networkAttributeName, name)) found.push({ tier, list: at, x, key: "networkAttributeName" });
          else if (x && typeof x === "object" && "operator" in x && x.type !== "category") {
            if (untSame(x.name, name)) found.push({ tier, list: at, x, key: "name" });
            if (x.isSpecificValue === false && untSame(x.value, name)) found.push({ tier, list: at, x, key: "value" });
          }
        }
      } else if (at && typeof at === "object" && untSame(at.networkAttributeName, name)) found.push({ tier, list: null, x: at, key: "networkAttributeName" });
      if (at && typeof at === "object") for (const v of Object.values(at)) if (v && typeof v === "object") walk(v, tier);
    };
    if (name) for (const t of untList(def.tiers)) walk(t.subnetworkDefinition, t);
    return found;
  }

  /** Gives an attribute a new name everywhere: a tier that named the old one would stop at nothing. */
  function untRename(def, i, name) {
    const a = def.attributes[i];
    if (!untOld.has(a)) untOld.set(a, a.name || "");
    a.name = name;
    untFollow(def);
  }
  /** The name by which the tiers know an attribute, while its own is empty or another's. */
  const untOld = new WeakMap();
  const untKnown = a => (untOld.has(a) ? untOld.get(a) : a.name);
  /**
   * Makes the tiers follow the new names, all at once: two attributes may have changed places. A name that is empty, or that
   * another attribute has or is still known by, is waited out; what names that other one must not be taken from it.
   */
  function untFollow(def) {
    const all = untList(def.attributes);
    let going = all.filter(a => untKnown(a) !== a.name && String(a.name || "").trim() && !all.some(o => o !== a && untSame(o.name, a.name)));
    for (let n = -1; n !== going.length;) {
      n = going.length;
      going = going.filter(a => !all.some(o => o !== a && !going.includes(o) && untSame(untKnown(o), a.name)));
    }
    const moves = going.map(a => [a, untNaming(def, untKnown(a))]);
    for (const [a, named] of moves) { for (const { x, key } of named) x[key] = a.name; untOld.set(a, a.name); }
  }

  /** Takes an attribute away with the conditions and totals that name it: how many tiers that touches. `dry` only counts. */
  function untTakeAttribute(def, i, dry) {
    const named = untNaming(def, untKnown(def.attributes[i])), tiers = new Set(named.map(n => n.tier)).size;
    if (dry) return tiers;
    for (const { list, x } of named) if (list?.includes(x)) list.splice(list.indexOf(x), 1);
    def.attributes.splice(i, 1);
    untFollow(def);
    return tiers;
  }

  /** The values an attribute's fields name, by value: what "is 1" means to people. `docs` are the layers' documents. */
  function untValueNames(def, name, fields) {
    const a = untList(def.attributes).find(x => untSame(x.name, name)), values = new Map();
    for (const f of untList(a?.fields)) {
      const layer = def.sources.find(s => s.sourceId === f.sourceId)?.layerId;
      const domain = untList(fields.get(layer)).find(x => untSame(x.name, f.field))?.domain;
      for (const v of untList(domain?.codedValues)) if (Number.isFinite(Number(v.code)) && !values.has(Number(v.code))) values.set(Number(v.code), v.name);
    }
    return values;
  }

  /** What is said when validating is over: of the errors there are now, whether or not this time made them. */
  const untValidated = (errors, dirty) => (errors === 1 ? "Validated. 1 error is left: it is listed here." : errors > 1 ? `Validated. ${errors.toLocaleString()} errors are left: they are listed here.`
    : dirty > 0 ? "Validated, but edits made meanwhile are left." : "Validated. There are no errors.");

  /** Whether a kind is still in the network: a rule about one that is gone is dropped. */
  const untHas = (def, side) => !!def.sources.find(s => s.sourceId === side.sourceId && untList(s.groups).some(g => g.code === side.group && untList(g.types).some(t => t.code === side.type)));

  /** The description as it is sent: without what is empty, and without what a trace network does not have. `fields` are each layer's. */
  function untSend(def, fields) {
    const it = JSON.parse(JSON.stringify(def));
    const int = (source, name) => /Integer/.test(untList(fields.get(source?.layerId)).find(f => untSame(f.name, name))?.type || "");
    if (it.trace) { it.tiers = []; it.terminalConfigurations = []; it.rules = []; }
    it.attributes = untList(it.attributes);
    for (const a of it.attributes) {
      if (untList(a.fields).length && (!a.usage || a.usage === "none")) {
        const known = a.fields.every(f => fields.has(it.sources.find(s => s.sourceId === f.sourceId)?.layerId));
        if (known) a.whole = a.fields.every(f => int(it.sources.find(s => s.sourceId === f.sourceId), f.field));
      }
    }
    const configurations = new Set(untList(it.terminalConfigurations).map(c => c.id));
    for (const s of it.sources) for (const g of untList(s.groups)) for (const t of untList(g.types)) if (t.terminalConfigurationId && !configurations.has(t.terminalConfigurationId)) t.terminalConfigurationId = 0;
    it.rules = untList(it.rules).filter(r => [r.from, r.to, r.via].every(s => !s || untHas(it, s)));
    return it;
  }

  /** What is wrong with a description before it is sent: where, and the sentence; null when nothing is. `saved` is the one the server has. */
  function untWrong(def, saved = null) {
    const twice = all => { const seen = new Set(); for (const [key, name] of all) { const k = String(name || "").trim().toLowerCase(); if (seen.has(k)) return key; seen.add(k); } return null; };
    if (!String(def.name || "").trim()) return { at: "name", say: "Name the network." };
    if (!(Number(def.tolerance) > 0)) return { at: "tolerance", say: "Enter a distance above zero." };
    if (!def.sources.some(s => untIsEdge(s.usage))) return { at: "roles", say: "Give at least one layer of lines the role Line." };
    for (const [part, word] of [["terminalConfigurations", "Name every terminal configuration."], ["attributes", "Name every network attribute."], ["tiers", "Name every tier."]]) {
      if (def.trace && part !== "attributes") continue;
      const all = untList(def[part]).map((x, i) => [`${part}.${i}.name`, x.name]);
      const empty = all.find(([, n]) => !String(n || "").trim());
      if (empty) return { at: empty[0], say: word };
      const same = twice(all);
      if (same) return { at: same, say: "Two have the same name. Give each its own." };
    }
    for (const [i, c] of untList(def.terminalConfigurations).entries()) {
      if (untList(c.terminals).length === 0) return { at: `terminal-add-${i}`, say: "A terminal configuration has at least one terminal." };
      const empty = c.terminals.findIndex(t => !String(t.name || "").trim());
      if (empty >= 0) return { at: `terminalConfigurations.${i}.terminals.${empty}.name`, say: "Name every terminal." };
      const path = untList(c.paths).findIndex(p => !String(p.name || "").trim());
      if (path >= 0) return { at: `terminalConfigurations.${i}.paths.${path}.name`, say: "Name every path." };
    }
    // An imported network may have an attribute that no layer gives a value; one made here that has none was not finished.
    const bare = untList(def.attributes).find(a => (!a.usage || a.usage === "none") && !untList(a.fields).length && !untList(saved?.attributes).some(x => x.id === a.id && !untList(x.fields).length));
    if (bare && def.sources.length) return { at: `attribute-${bare.id}-${def.sources.find(s => s.usage !== "subnetLine").sourceId}`, say: `No layer gives ${bare.name} a value. Choose its field on at least one layer, or remove the network attribute.`, open: `attribute-${bare.id}` };
    if (def.trace) return null;
    const known = name => untList(def.attributes).some(a => untSame(a.name, name));
    for (const [i, t] of untList(def.tiers).entries()) {
      const how = t.subnetworkDefinition?.traceConfiguration, q = `tiers.${i}.subnetworkDefinition.traceConfiguration`;
      for (const [j, c] of untList(how?.conditionBarriers).entries()) {
        if (c.type === "category" ? !c.value : !c.name) return { at: `tiers.${i}.what.${j}`, say: "Choose what the condition reads, or remove the condition." };
        if (c.type === "category") continue;
        if (!known(c.name)) return { at: `tiers.${i}.what.${j}`, say: "The condition names a network attribute that does not exist. Choose another, or remove the condition." };
        if (c.isSpecificValue !== false && String(c.value ?? "") === "") return { at: `${q}.conditionBarriers.${j}.value`, say: "Give the condition a value, or remove the condition." };
      }
      for (const [j, f] of untList(how?.functions).entries()) {
        if (!f.networkAttributeName || !known(f.networkAttributeName)) return { at: `${q}.functions.${j}.networkAttributeName`, say: "Choose the network attribute of the total, or remove the total." };
      }
    }
    return null;
  }

  /** The network's data element in what a file holds: the answer of queryDataElements, an entry of it, or the element itself. */
  function untElement(json) {
    if (!json || typeof json !== "object") return null;
    const inside = untList(json.layerDataElements).map(e => e.dataElement).find(e => Array.isArray(e?.domainNetworks));
    return inside || (Array.isArray(json.dataElement?.domainNetworks) ? json.dataElement : Array.isArray(json.domainNetworks) ? json : null);
  }

  /** The rows of a rules table in what a file holds: a query's answer, or a plain array. */
  function untRuleRows(json) {
    const rows = Array.isArray(json) ? json : Array.isArray(json?.features) ? json.features : Array.isArray(json?.rows) ? json.rows : null;
    if (!rows || rows.length === 0) return null;
    const flat = rows.map(r => r?.attributes || r);
    return Object.keys(flat[0] || {}).some(k => untSame(k, "ruletype")) ? flat : null;
  }

  /** The layers an ArcGIS network's description names, with what each is. */
  function untSources(element) {
    return untList(element.domainNetworks).flatMap(d => [...untList(d.junctionSources), ...untList(d.edgeSources)].map(s => {
      const word = String(s.utilityNetworkFeatureClassUsageType || "").replace("esriUNFCUT", "");
      return { layerId: s.layerId, sourceId: s.sourceId, usage: word.charAt(0).toLowerCase() + word.slice(1), domain: d.domainNetworkAliasName || d.domainNetworkName || "",
        kinds: untList(s.assetGroups).map(g => g.assetGroupName).filter(Boolean) };
    })).filter(s => s.usage);
  }

  /** Whether a layer is one the server made for a network of this service. They stay when the network is removed, and the next one takes them. */
  const untOwn = (service, layer) => /^(Dirty_Areas|Associations|Subnetworks|Rules|Subnet_Lines(_\d+)?)$/i
    .test(String(layer).toLowerCase().startsWith(`${service}_`.toLowerCase()) ? String(layer).slice(service.length + 1) : "");

  /** Which layer here each of them is: the one with the same number, else the only one left that can have its role. */
  function untGuess(sources, layers) {
    const fits = (s, l) => (s.usage === "subnetLine" ? /Polyline/.test(l.geometryType || "") : untRoles(l, false).includes(s.usage));
    const guess = new Map(), used = new Set();
    for (const s of sources) { const l = layers.find(x => x.id === s.layerId && fits(s, x)); if (l) { guess.set(s.layerId, l.id); used.add(l.id); } }
    for (const s of sources.filter(x => !guess.has(x.layerId))) {
      const left = layers.filter(l => !used.has(l.id) && fits(s, l));
      if (left.length === 1 && s.usage !== "subnetLine") { guess.set(s.layerId, left[0].id); used.add(left[0].id); }
    }
    return guess;
  }

  /** The subnetworks of a network from the rows of its table: one for each name in a tier, with its controllers. */
  function untSubnetworks(rows) {
    const all = new Map();
    for (const raw of rows) {
      const r = Object.fromEntries(Object.entries(raw).map(([k, v]) => [k.toLowerCase(), v]));
      const key = JSON.stringify([r.domainnetworkname, r.tiername, r.subnetworkname]);
      const one = all.get(key) || { name: r.subnetworkname || "", domain: r.domainnetworkname || "", tier: r.tiername || "", dirty: 0, updated: null, controllers: [] };
      all.set(key, one);
      one.dirty = Math.max(one.dirty, Number(r.isdirty) || 0);
      if (!Number(r.isdeleted)) one.controllers.push(r.subnetworkcontrollername || "");
      if (r.lastupdatesubnetwork) one.updated = Math.max(one.updated || 0, r.lastupdatesubnetwork);
    }
    return [...all.values()].sort((a, b) => a.tier.localeCompare(b.tier) || a.name.localeCompare(b.name, undefined, { numeric: true }));
  }

  const pure = { untOwn, untRoles, untNew, untPut, untKinds, untKindName, untKindsOf, untSend, untWrong, untElement, untRuleRows, untSources, untGuess, untSubnetworks, untMatches, untFitRules, untTakeSet, untGone, untLost, untRename, untTakeAttribute, untPlain, untValueNames, untValidated };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }
  root.GraticulaUtility = pure;

  // --------------------------------------------------------------------------------------------------- words and requests

  const $ = id => document.getElementById(id);

  const UNT_USAGE = {
    device: ["Device", "Something flows through it, and it may open, close or feed: a switch, a valve, a transformer."],
    junction: ["Junction", "A place where lines meet or end: a joint, a tap."],
    line: ["Line", "It carries the flow: a cable, a pipe."],
    assembly: ["Assembly", "It holds devices: a switchgear, a pump station."],
    structureJunction: ["Structure point", "It carries others: a pole, a manhole."],
    structureLine: ["Structure line", "It carries others: a duct, a trench."],
    structureBoundary: ["Structure area", "It holds others: a substation."],
    junctionObject: ["Junction without a shape", "A row of a table that takes part, such as a port."],
    edgeObject: ["Line without a shape", "A row of a table that joins two others, such as a strand."],
    structureJunctionObject: ["Structure without a shape", "A row of a table that carries others, such as a rack."],
    structureEdgeObject: ["Structure line without a shape", "A row of a table that carries others, such as one duct of a bank."],
    subnetLine: ["Subnetwork line", "The server writes it."],
  };
  const UNT_RULES = {
    junctionEdge: "Junction-edge: a line ends at a point", edgeJunctionEdge: "Edge-junction-edge: two lines meet",
    junctionJunction: "Junction-junction: two points are joined without a line",
    containment: "Containment: one holds the other", attachment: "Structural attachment: one carries the other",
  };
  const UNT_DISTANCES = {
    metres: "Distance at which two ends count as connected (metres)", feet: "Distance at which two ends count as connected (feet)",
    usFeet: "Distance at which two ends count as connected (US survey feet)", degrees: "Distance at which two ends count as connected (degrees)",
  };
  const UNT_OPERATORS = { equal: "is", notEqual: "is not", greaterThan: "is greater than", greaterThanEqual: "is at least", lessThan: "is less than", lessThanEqual: "is at most",
    includesTheValues: "includes", doesNotIncludeTheValues: "does not include", includesAny: "includes any of", doesNotIncludeAny: "includes none of" };
  const UNT_FUNCTIONS = { add: "Sum", average: "Average", count: "Count", min: "Minimum", max: "Maximum", subtract: "Difference" };

  /** The server's sentences this page shows, so that each has its translation. */
  const UNT_SAID = [
    "A view has no network of its own. Set it up on the service the view shows.",
    "A network is kept in a hosted feature service. This one shows registered data.",
    "The service has no layers yet. Add the lines and devices first.",
    "The network's own layers are added to the service, which its versions do not allow. Turn versions off, set up the network, and turn them on again.",
    "Asset group {0}, type {1} is not one that the network knows.",
    "The feature has no shape, so nothing can connect to it.",
    "Another junction or device is in the same place, so a line there cannot tell which it meets.",
    "The line has no shape, so it connects nothing.",
    "The line meets a device with {0} terminals, and it does not say which one it is on.",
    "No rule connects {0} to {1}.",
    "No rule connects two lines where only lines meet: {0}.",
    "An association of the feature names another that is not in the network.",
    "No rule allows the association between {0} and {1}.",
    "A connectivity association does not say which terminal it is on.",
    "The layers of a network are kept in one coordinate system. '{0}' is in {1}, others are in {2}.",
    "'{0}' has no field called '{1}'.",
    "'{0}' cannot take the role it was given, which needs {1}.",
    "'{0}' is being edited by '{1}'.",
  ];

  const untPath = s => (s.folder ? `${encodeURIComponent(s.folder)}/` : "") + encodeURIComponent(s.name);
  const untUrl = (s, face) => `/rest/services/${untPath(s)}/${face}`;
  const untFace = s => untUrl(s, s.trace ? "TraceNetworkServer" : "UtilityNetworkServer");
  const untAdmin = s => `/admin/services/${encodeURIComponent(s.name)}/network?folder=${encodeURIComponent(s.folder)}`;
  const untWhen = ms => (ms ? new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" }) : "Never");

  /** A request whose failure is a sentence, also when there was no answer at all. */
  async function untApi(url, options) {
    try { return await api(url, options); } catch (e) {
      if (!e.status && e instanceof TypeError) throw new Error("The server could not be reached. Try again.");
      throw e;
    }
  }

  async function untAsk(url, form) {
    const answer = await untApi(url, form && { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: new URLSearchParams({ ...form, f: "json" }) });
    if (answer?.error) throw new Error(answer.error.message || "The server refused it.");
    return answer;
  }

  /** Every row of a query, page by page. */
  async function untRows(url, form) {
    const rows = [];
    for (let at = 0; ;) {
      const got = await untAsk(`${url}/query`, { where: "1=1", returnGeometry: "false", ...form, resultOffset: String(at) });
      rows.push(...untList(got.features));
      if (!got.exceededTransferLimit || !untList(got.features).length) return rows;
      at = rows.length;
    }
  }

  /** A line in a live region that is already on the page, emptied first so the same sentence twice is said twice. */
  let untSaying = 0, untCounting = 0;
  /** Says a count when the typing that changed it has stopped. */
  const untSayLater = message => { clearTimeout(untCounting); untCounting = setTimeout(() => untSay(message), 700); };
  function untSay(message, bad = false) {
    const line = $("untSays");
    clearTimeout(untSaying);
    clearTimeout(untCounting);
    if (!line) return;
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) untSaying = setTimeout(() => { if ($("untSays") === line) line.textContent = message; }, 30);
  }

  /**
   * A redraw that waits for the press that is under way. Leaving a field changes it, and drawing the form then took the
   * button away between the press and its release, so the press did nothing (ux review 2026-12-28, C1).
   */
  let untPressed = false, untDue = null;
  function untSoon() {
    untDue = unt?.draft || null;
    if (!untPressed) setTimeout(untFlush, 0);
  }
  function untFlush() {
    if (!untDue || untPressed || untWork()) return;
    if (untDue !== unt?.draft || unt.page !== "setup") { untDue = null; return; }
    // The press may have opened or closed a part, which is heard of only after this.
    for (const x of [...document.querySelectorAll("#untBody [data-unt-details]")].filter(x => x.open !== unt.open.has(x.dataset.untDetails))) untOpened(x);
    untDrawSetup();
  }

  /** Takes note of whether a part of the form is open; true when that is new. One asset type of a layer is open at a time. */
  function untOpened(x) {
    const key = x.dataset.untDetails, own = /^kind-\d+-/.exec(key)?.[0];
    if (x.open === unt.open.has(key)) return false;
    if (x.open && own) for (const k of [...unt.open]) if (k.startsWith(own)) unt.open.delete(k);
    if (x.open) unt.open.add(key); else unt.open.delete(key);
    return true;
  }

  // ------------------------------------------------------------------------------------------------ the block in Settings

  const untOf = doc => { const c = doc?.controllerDatasetLayers || {}; return c.utilityNetworkLayerId ?? c.traceNetworkLayerId ?? null; };
  const untFactName = doc => (doc?.controllerDatasetLayers?.utilityNetworkLayerId === undefined ? "Trace network" : "Utility network");

  // The address the page was opened with: it is rewritten to the item's before this file runs.
  let untAsked = /[?&]network=open\b/.test(performance.getEntriesByType("navigation")[0]?.name || "");

  /** The service on the page: its item, or its address alone while the item is still being read. */
  let untAt = null;
  function untItem() {
    if (typeof serviceItem !== "undefined" && serviceItem) return serviceItem;
    return untAt && { bare: untAt.name, folder: untAt.folder || "", title: untAt.name };
  }

  function untDraw(box, at) {
    if (!box) return;
    untAt = at;
    box.innerHTML = `
      <h4 id="untHead">Network</h4>
      <div class="setting"><span class="q">Status:</span>
        <span class="val" id="untState">reading…</span>
        <span><button type="button" class="tiny" data-unt-open aria-describedby="untState" hidden>Set up a network</button></span></div>
      <p class="hint">A network knows what is connected to what in this service's layers, so that you can ask what feeds a place, what loses its
        supply when a switch opens, or which valves shut off a pipe. ArcGIS Pro and Map Viewer's Trace tool work with it.</p>`;
    untReadState();
  }

  async function untReadState() {
    const item = untItem();
    if (!item) return;
    try {
      const doc = await untAsk(`${untUrl({ name: item.bare, folder: item.folder || "" }, "FeatureServer")}?f=json`);
      const line = $("untState"), there = untOf(doc) !== null;
      if (typeof serviceDoc !== "undefined" && serviceDoc) serviceDoc.controllerDatasetLayers = doc.controllerDatasetLayers;
      untFact(doc);
      if (!line) return;
      line.textContent = there ? untFactName(doc) : "No network";
      const button = document.querySelector("#untBox [data-unt-open]");
      button.textContent = there ? "Open network" : "Set up a network";
      button.hidden = false;
      if (Date.now() < untRefocus && document.activeElement === document.body) button.focus();
      // `?network=open` is Map Viewer's link to this dialog: opened once, and not again when the tab is drawn again.
      if (untAsked) { untAsked = false; if (!$("untDialog").open) untOpen(button); }
    } catch (e) {
      if ($("untState")) $("untState").textContent = `Could not be read: ${e.message || e}`;
    }
  }

  /** The Network row among the service's facts, which has to follow the set-up without the page being drawn again. */
  function untFact(doc) {
    const list = $("svcFacts"), there = list?.querySelector("dd:has(> [data-unt-open])"), on = untOf(doc) !== null;
    if (on && list && !there) list.insertAdjacentHTML("beforeend", `<dt>${untFactName(doc)}</dt><dd><button type="button" class="linkbtn" data-unt-open>Open network</button></dd>`);
    else if (on && there) there.previousElementSibling.textContent = untFactName(doc);
    else if (there) { there.previousElementSibling?.remove(); there.remove(); }
  }

  // ------------------------------------------------------------------------------------------------------- the dialog

  /** How many rows are shown at first; of more rules than that, fewer, because the form goes on around them. */
  const UNT_PAGE = 25, UNT_FEW = 10;

  /** What the dialog shows: the service, its layers and their fields, the network, and the set-up being edited. */
  let unt = null;
  let untReturn = null;
  /** Until when the way in takes the focus as the page is drawn again, which happens more than once. */
  let untRefocus = 0;
  /** What is under way, by service, with the sentence that says so. It goes on when the dialog is closed. */
  const untWorks = new Map();
  const untKey = s => `${s.folder}/${s.name}`;
  const untWork = () => (unt ? untWorks.get(untKey(unt)) : undefined);
  const UNT_ACTS = "#untValidate, #untOn, #untOff, #untRemove, #untChange, #untSetUp, #untImport, #untSave, #untTake, #untBack, #untRules, #untSubs [data-unt-update], #untSubs [data-unt-all]";
  /** Shows on every button that changes the network whether one of them may be pressed now. */
  function untMark() {
    const busy = !!untWork();
    for (const b of $("untDialog").querySelectorAll(UNT_ACTS)) if (busy) b.setAttribute("aria-disabled", "true"); else b.removeAttribute("aria-disabled");
  }

  async function untOpen(from) {
    const item = untItem();
    if (!item) return;
    untReturn = from;
    unt = { name: item.bare, folder: item.folder || "", title: item.title || item.bare, manages: item.manages !== false && !item.isView, layers: [], fields: new Map(), docs: new Map(), open: new Set(), finds: new Map(), draft: null, touched: false };
    $("untDialog").classList.remove("wide");
    $("untBody").innerHTML = `<p class="hint">Loading the network…</p>`;
    $("untFoot").innerHTML = `<p class="hint fill" id="untSays" role="status" aria-live="polite"></p><span id="untActions"></span>`;
    $("untTitle").textContent = "Network";
    if (!$("untDialog").open) $("untDialog").showModal();
    $("untTitle").focus();
    await untMain();
  }

  /** Says something of a service whose dialog is closed. The sentence is translated by itself: behind a name it would be read as another. */
  function untTell(state, say, ok) {
    const i18n = root.GraticulaI18n;
    const all = `${state.title}: ${(typeof i18n?.translate === "function" && i18n.translate(say)) || say}`;
    toast(all, ok);
    // Behind another service's dialog a toast is not read out: it is said in the dialog too, unless work there is being said.
    if (unt && $("untDialog")?.open && !untWork()) untSay(all, !ok);
  }

  /**
   * Runs one piece of work: a second press does nothing, the pressed button keeps the focus, and a refusal is said. `over`
   * says that it is done where the dialog was closed meanwhile. `work` is given the service: `unt` may be another by then.
   */
  async function untDo(button, saying, work, over = null) {
    if (untWork()) return false;
    const state = unt, key = untKey(state);
    // The dialog may have been closed meanwhile, and opened again on the same service: what happened is said there.
    const here = () => unt === state || (!!unt && untKey(unt) === key && unt.page === "main");
    untWorks.set(key, saying || "Loading…");
    button?.setAttribute("aria-disabled", "true");
    untMark();
    if (saying) untSay(saying);
    try {
      await work(state);
      if (!here() && over) { const [say, bad] = [over()].flat(); untTell(state, say, !bad); }
      return here();
    } catch (e) {
      if (here()) untSay(e.message || String(e), true);
      else if (saying) untTell(state, String(e.message || e), false);
      return false;
    } finally {
      untWorks.delete(key);
      button?.removeAttribute("aria-disabled");
      untMark();
      if (!unt) untReadState();
      setTimeout(untFlush, 0);
    }
  }

  /**
   * The network's page: its state, its errors and its subnetworks; or what to do where there is none. `focus` is a control's
   * id. What is said may be a function: it is asked when the page is read, for a sentence about what the page shows.
   */
  async function untMain(say = "", focus = null, bad = false) {
    const state = unt;
    $("untDialog").classList.remove("wide");
    state.page = "main";
    state.draft = null;
    state.touched = false;
    try {
      const doc = await untAsk(`${untUrl(state, "FeatureServer")}?f=json`);
      const id = untOf(doc);
      state.id = id;
      state.trace = id !== null && doc.controllerDatasetLayers.utilityNetworkLayerId === undefined;
      state.layers = [...untList(doc.layers).filter(l => l.id !== id).map(l => ({ id: l.id, name: l.name, geometryType: l.geometryType, own: untOwn(state.name, l.name) })), ...untList(doc.tables).map(l => ({ id: l.id, name: l.name, table: true, own: untOwn(state.name, l.name) }))];
      if (id === null) {
        const setup = state.manages ? await untAsk(untAdmin(state)) : { refusal: null };
        if (unt !== state) return;
        state.refusal = setup.refusal;
        state.unit = setup.unit || null;
        state.definition = null;
        untDrawNone();
      } else {
        const [elements, layer, face, moments, setup] = await Promise.all([
          untAsk(`${untUrl(state, "FeatureServer")}/queryDataElements`, { layers: `[${id}]` }),
          untAsk(`${untUrl(state, "FeatureServer")}/${id}?f=json`), untAsk(`${untFace(state)}?f=json`),
          untAsk(`${untFace(state)}/queryNetworkMoments`, {}), state.manages ? untAsk(untAdmin(state)).catch(() => null) : null,
        ]);
        state.net = root.GraticulaTrace.read(elements.layerDataElements[0].dataElement, state.trace);
        state.system = layer.systemLayers || {};
        state.edits = face.userMayEdit === true;
        state.owns = face.userMayManage === true;
        state.definition = setup?.definition || null;
        state.unit = setup?.unit || null;
        state.moments = Object.fromEntries(untList(moments.networkMoments).map(m => [m.moment, m.time * 1000]));
        state.on = moments.validNetworkTopology === true;
        const own = new Set(Object.values(state.system));
        for (const l of state.layers) l.own ||= own.has(l.id);
        const face0 = untUrl(state, "FeatureServer");
        const [marks, subs] = await Promise.all([
          Number.isInteger(state.system.dirtyAreasLayerId) ? untRows(`${face0}/${state.system.dirtyAreasLayerId}`, { outFields: "*" }) : [],
          Number.isInteger(state.system.subnetworksTableId) ? untRows(`${face0}/${state.system.subnetworksTableId}`, { outFields: "*" }) : [],
        ]);
        if (unt !== state) return;
        state.errors = marks.filter(m => Number(m.attributes.errorcode) > 0);
        state.dirty = marks.length - state.errors.length;
        state.subs = untSubnetworks(subs.map(r => r.attributes));
        state.shown = UNT_PAGE;
        state.subsShown = UNT_PAGE;
        await untNumbers(state);
        if (unt !== state) return;
        untDrawNet();
      }
    } catch (e) {
      if (unt !== state) return;
      $("untTitle").textContent = "Network";
      $("untBody").innerHTML = `<p>The network could not be read.</p>`;
      $("untActions").innerHTML = `<button type="button" id="untAgain">Try again</button>`;
      untSay(e.message || String(e), true);
      $("untAgain").focus();
      return;
    }
    // Work that was begun before the dialog was closed is still under way.
    const going = untWork();
    if (going) { untMark(); if (!say) say = going; }
    if (typeof say === "function") ({ say, focus = focus, bad = false } = say(state));
    untSay(say, bad);
    ((focus && $(focus)) || $("untTitle")).focus();
  }

  /** The object ids of the features the errors on the page are about: what people find a feature by. */
  async function untNumbers(state) {
    const by = new Map();
    for (const m of state.errors.slice(0, state.shown)) {
      const layer = state.net.sources.get(m.attributes.sourceid)?.layer;
      if (m.oid !== undefined || layer === undefined || !m.attributes.guid) continue;
      m.oid = null;
      by.set(layer, [...(by.get(layer) || []), m]);
    }
    await Promise.all([...by].map(async ([layer, all]) => {
      try {
        const doc = await untLayerDoc(layer), key = doc.globalIdField || untList(doc.fields).find(f => /GlobalID/.test(f.type))?.name || "globalid";
        const got = await untAsk(`${untUrl(state, "FeatureServer")}/${layer}/query`, { where: `${key} IN (${all.map(m => `'${String(m.attributes.guid).replace(/[^\w-]/g, "")}'`).join(",")})`, outFields: `${key},${doc.objectIdField}`, returnGeometry: "false" });
        const plain = v => String(v || "").replace(/[{}]/g, "").toLowerCase();
        const ids = new Map(untList(got.features).map(f => [plain(f.attributes[key]), f.attributes[doc.objectIdField]]));
        for (const m of all) m.oid = ids.get(plain(m.attributes.guid)) ?? null;
      } catch { /* The GlobalID is there without it. */ }
    }));
  }

  function untDrawNone() {
    $("untTitle").textContent = "Network";
    $("untBody").innerHTML = `<p>This service has no network.</p>
      ${!unt.manages ? `<p class="hint">Its owner or an administrator can set one up.</p>` : unt.refusal ? `<p class="untwarn" id="untRefusal">${h(unt.refusal)}</p>` : `
      <p class="hint">Say which of its layers are lines and devices, and what may connect to what. The features stay where they are. The server adds a few layers of its own to the service, for associations, subnetworks and errors.</p>
      <p class="hint">If the network already exists in ArcGIS, import its description instead: it brings the terminals, tiers and rules along.</p>`}`;
    $("untActions").innerHTML = unt.manages && !unt.refusal ? `<button type="button" id="untImport">Import from ArcGIS</button>
      <button type="button" class="primary" id="untSetUp">Set up</button>` : "";
  }

  function untDrawNet() {
    const s = unt;
    $("untTitle").innerHTML = `<bdi translate="no">${h(s.definition?.name || s.net.name || s.title)}</bdi>`;
    const errors = s.errors.length, validated = Math.max(s.moments.fullValidateTopology || 0, s.moments.partialValidateTopology || 0);
    const state = !s.on ? "Off" : s.dirty > 0 ? "Has edits to validate" : errors > 0 ? "Has errors" : "Validated";
    const stale = s.on && !s.trace ? s.subs.filter(x => x.dirty > 0).length : 0;
    const say = !s.on ? "Nothing can be traced until the network is turned on. Turning it on reads every feature and finds what is connected."
      : s.dirty > 0 ? "A trace that meets an edit which is not validated stops with an error, or leaves the edit out." : errors > 0 && s.edits ? s.trace ? "Correct the features below, then validate again." : "Correct the features below, or add the rule that is missing in the set-up. Then validate again." : "";
    $("untBody").innerHTML = `
      <dl class="untfacts"><div><dt>Kind</dt><dd>${s.trace ? "Trace network" : "Utility network"}</dd></div>
        <div><dt>State</dt><dd>${state}</dd></div>
        <div><dt>Last validated</dt><dd>${s.on && validated ? `<bdi>${h(untWhen(validated))}</bdi>` : "—"}</dd></div>
        ${s.on ? `<div><dt>Edits to validate (dirty areas)</dt><dd>${num(s.dirty)}</dd></div><div><dt>Errors</dt><dd>${num(errors)}</dd></div>` : ""}</dl>
      ${say ? `<p class="hint">${say}</p>` : ""}
      ${s.on && errors > 0 && s.definition && !s.trace ? `<p><button type="button" class="linkbtn" id="untRules">Open the rules</button></p>` : ""}
      ${stale > 0 ? `<p class="hint">${stale === 1 ? "1 subnetwork must be updated." : `${num(stale)} subnetworks must be updated.`}</p>` : ""}
      <div class="row">${s.on ? (s.edits ? `<button type="button" id="untValidate">Validate</button>` : "")
        : s.owns ? `<button type="button" class="primary" id="untOn">Turn on</button>` : ""}
        ${s.on ? `<a class="btn" href="webmap.html?service=${encodeURIComponent(s.folder ? `${s.folder}/${s.name}` : s.name)}" target="_blank" rel="noopener">Open in Map Viewer<span class="sr-only"> (new tab)</span></a>` : ""}
        ${s.on && s.owns ? `<button type="button" class="ghost" id="untOff">Turn off</button>` : ""}</div>
      ${s.on && !s.edits ? `<p class="hint">You can view and trace the network. To validate it, you need edit access to the service.</p>` : !s.on && !s.owns ? `<p class="hint">Its owner or an administrator can turn it on.</p>` : ""}
      ${s.on && errors > 0 ? `<h4 id="untErrorsHead" tabindex="-1">Errors</h4><ul class="untlist" id="untErrors"></ul>` : ""}
      ${s.trace ? "" : `<h4 id="untSubsHead" tabindex="-1">Subnetworks</h4><div id="untSubs"></div>`}
      ${s.definition ? `<h4>Set-up</h4><dl class="untfacts"><div><dt>Layers</dt><dd>${num(s.definition.sources.filter(x => x.usage !== "subnetLine").length)}</dd></div>
        ${s.trace ? "" : `<div><dt>Tiers</dt><dd>${num(s.definition.tiers.length)}</dd></div><div><dt>Rules</dt><dd>${num(s.definition.rules.length)}</dd></div>`}</dl>
        <div class="row"><button type="button" id="untChange">Change the set-up</button>${s.trace ? "" : `<button type="button" id="untImport">Import from ArcGIS</button>`}
          <button type="button" class="danger" id="untRemove">Remove the network</button></div>` : ""}`;
    $("untActions").innerHTML = "";
    if (s.on && errors > 0) untDrawErrors();
    if (!s.trace) untDrawSubs();
  }

  function untDrawErrors() {
    const s = unt, service = s.folder ? `${s.folder}/${s.name}` : s.name;
    $("untErrors").innerHTML = s.errors.slice(0, s.shown).map((m, i) => {
      const a = m.attributes, layer = s.layers.find(l => l.id === s.net.sources.get(a.sourceid)?.layer), drawn = layer && !layer.table && Number.isFinite(m.oid);
      return `<li id="untE${i}" tabindex="-1"><span><b><bdi translate="no">${h(layer?.name || String(a.sourceid))}</bdi></b> ${Number.isFinite(m.oid) ? `<span>Object ID ${h(String(m.oid))}</span> ` : ""}<br><span>${h(a.errormessage || "")}</span><br><bdi class="unthid" translate="no">${h(String(a.guid || ""))}</bdi></span>
        ${drawn ? `<a href="webmap.html?service=${encodeURIComponent(service)}&feature=${layer.id},${m.oid}" target="_blank" rel="noopener" aria-describedby="untE${i}">Show on the map<span class="sr-only"> (new tab)</span></a>` : ""}</li>`;
    }).join("") + (s.errors.length > s.shown ? `<li><button type="button" class="tiny" id="untMoreErrors">Show more</button></li>` : "");
  }

  function untDrawSubs() {
    const s = unt, tiers = s.net.tiers;
    if (tiers.length === 0) { $("untSubs").innerHTML = `<p class="hint">The network has no tiers, so it has no subnetworks. Add a tier in the set-up to follow what one source feeds.</p>`; return; }
    if (s.subs.length === 0) { $("untSubs").innerHTML = `<p class="hint">There are none yet. In Map Viewer, open Trace, add the device where the flow begins, and make it a subnetwork controller.</p>`; return; }
    let left = s.subsShown;
    $("untSubs").innerHTML = tiers.map((t, ti) => {
      const all = s.subs.filter(x => x.tier === t.name && x.domain === t.domain), here = all.slice(0, Math.max(0, left));
      left -= here.length;
      if (!all.length || !here.length) return "";
      const dirty = all.filter(x => x.dirty > 0).length;
      return `<table><caption><span><b><bdi translate="no">${h(t.name)}</bdi></b></span>${dirty && s.edits && s.on ? ` <button type="button" class="tiny" data-unt-all="${ti}" id="untAll${ti}">Update all in this tier</button>` : ""}</caption>
        <thead><tr><th scope="col">Subnetwork</th><th scope="col">Controllers</th><th scope="col">Last updated</th><th scope="col">State</th></tr></thead><tbody>${here.map(x => {
          const i = s.subs.indexOf(x);
          return `<tr><th scope="row" tabindex="-1" id="untS${i}"><bdi translate="no">${h(x.name)}</bdi></th><td><span class="untlabel" aria-hidden="true">Controllers:</span> <bdi translate="no">${h(x.controllers.join(", ")) || "—"}</bdi></td><td><span class="untlabel" aria-hidden="true">Updated:</span> <bdi>${h(untWhen(x.updated))}</bdi></td>
            <td><span>${x.dirty === 2 ? "Not valid" : x.dirty ? "Must be updated" : x.controllers.length ? "Up to date" : "No controller"}</span>${x.dirty && s.edits && s.on ? ` <button type="button" class="tiny" data-unt-update="${i}" id="untUp${i}">Update<span class="sr-only"> <bdi translate="no">${h(x.name)}</bdi></span></button>` : ""}</td></tr>`;
        }).join("")}</tbody></table>`;
    }).join("") + (s.subs.length > s.subsShown ? `<button type="button" class="tiny" id="untMoreSubs">Show more</button>` : "");
  }

  const untAfter = state => ({ say: untValidated(state.errors.length, state.dirty), focus: state.errors.length ? "untErrorsHead" : "untValidate" });

  /** Validates everything: the extent is the whole of any reference system a layer may be in. */
  const untValidateAll = state => untAsk(`${untFace(state)}/validateNetworkTopology`, {});

  async function untValidate(button) {
    if (await untDo(button, "Validating the network…", untValidateAll, () => "The network is validated.")) await untMain(untAfter);
  }

  async function untOn(button) {
    let wrong = null;
    if (!await untDo(button, "Turning the network on. A large one takes a few minutes…", async state => {
      await untAsk(`${untFace(state)}/enableTopology`, {});
      try { await untValidateAll(state); } catch (e) { wrong = e.message || String(e); }
    }, () => (wrong ? [`The network is on, but it was not validated: ${wrong}`, true] : "The network is on."))) return;
    await untMain(wrong ? `The network is on, but it was not validated: ${wrong}` : state => {
      const n = state.errors.length;
      return { say: n === 1 ? "The network is on. It has 1 error: it is listed here." : n > 1 ? `The network is on. It has ${num(n)} errors: they are listed here.` : "The network is on, and there are no errors.",
        focus: n ? "untErrorsHead" : "untValidate" };
    }, "untValidate", !!wrong);
  }

  async function untOff(button) {
    const state = unt;
    if (!await askServerConfirm({ title: "Turn the network off?", body: "Nobody can trace it until it is turned on again. The subnetworks and associations stay.", action: "Turn off", danger: false }) || unt !== state) return;
    if (await untDo(button, "Turning the network off…", at => untAsk(`${untFace(at)}/disableTopology`, {}), () => "The network is off.")) await untMain("The network is off.", "untOn");
  }

  async function untUpdate(button, one, tier) {
    let failed = [];
    const t = one ? { domain: one.domain, name: one.tier } : { domain: tier.domain, name: tier.name };
    if (!await untDo(button, one ? "Updating the subnetwork…" : "Updating the subnetworks…", async () => {
      const got = await untAsk(`${untFace(unt)}/updateSubnetwork`, { domainNetworkName: t.domain, tierName: t.name, ...(one ? { subnetworkName: one.name } : { allSubnetworksInTier: "true", continueOnFailure: "true" }) });
      failed = untList(got.failures);
    }, () => (failed.length ? [`${num(failed.length)} subnetworks were not updated. ${failed[0].subnetworkName}: ${failed[0].message}`, true] : one ? "The subnetwork was updated." : "The subnetworks were updated."))) return;
    await untMain(failed.length ? `${num(failed.length)} subnetworks were not updated. ${failed[0].subnetworkName}: ${failed[0].message}` : one ? "The subnetwork was updated." : "The subnetworks were updated.", "untSubsHead", failed.length > 0);
  }

  async function untRemove(button) {
    const state = unt;
    if (!await askServerConfirm({ title: "Remove the network?", body: "The set-up, the saved traces and what was validated are lost. The features stay, and so do the layers that the server added. This cannot be undone.", action: "Remove network" }) || unt !== state) return;
    if (await untDo(button, "Removing the network…", at => untApi(untAdmin(at), { method: "DELETE" }), () => "The network was removed.")) { untReadState(); await untMain("The network was removed."); }
  }

  // ------------------------------------------------------------------------------------------------- the set-up's form

  const untFieldsOf = id => unt.fields.get(id) || [];

  /** Reads a layer's document once: its fields and the names of their values. */
  async function untLayerDoc(id) {
    if (!unt.docs.has(id)) {
      const state = unt, doc = await untAsk(`${untUrl(unt, "FeatureServer")}/${id}?f=json`);
      state.docs.set(id, doc);
      state.fields.set(id, untList(doc.fields));
    }
    return unt.docs.get(id);
  }

  /** The kinds a layer holds, read from its rows and its value lists. */
  async function untReadKinds(source) {
    const state = unt, doc = await untLayerDoc(source.layerId), names = untNames(source, doc);
    const asked = [source.groupField, source.typeField].filter(Boolean);
    const rows = asked.length ? await untRows(`${untUrl(unt, "FeatureServer")}/${source.layerId}`, { outFields: asked.join(","), returnDistinctValues: "true" }) : [];
    const read = (a, n) => (n ? a[Object.keys(a).find(k => untSame(k, n))] : null);
    if (unt !== state) return;
    source.groups = untKinds(source, rows.map(r => ({ group: read(r.attributes, source.groupField), type: read(r.attributes, source.typeField) })), names);
    unt.docs.get(source.layerId).kindsRead = true;
  }

  /** The names a layer's own value lists and subtypes give its groups and types. */
  function untNames(source, doc) {
    const names = { group: {}, type: {} };
    const values = f => Object.fromEntries(untList(f?.domain?.codedValues).map(v => [v.code, v.name]));
    const field = n => untList(doc.fields).find(f => untSame(f.name, n));
    if (source.groupField) names.group = values(field(source.groupField));
    if (source.typeField) names.type["*"] = values(field(source.typeField));
    if (source.groupField && untSame(doc.subtypeField, source.groupField)) {
      for (const st of untList(doc.subtypes)) {
        names.group[st.code] = st.name;
        const own = Object.entries(st.domains || {}).find(([k]) => untSame(k, source.typeField))?.[1];
        if (untList(own?.codedValues).length) names.type[st.code] = values({ domain: own });
      }
    }
    return names;
  }

  /** The set-up, opened at its rules: where an error says that one is missing. */
  async function untRules(button) {
    await untSetUp(button);
    if (unt?.page === "setup") untJump("unt-rules");
  }
  function untJump(id) { const at = $(id); at.scrollIntoView({ block: "start" }); at.focus({ preventScroll: true }); }

  async function untSetUp(button) {
    const state = unt;
    const draft = state.definition ? JSON.parse(JSON.stringify(state.definition)) : untNew(state.title, false, state.unit?.tolerance);
    if (await untDo(button, "Loading the layers…", () => Promise.all(draft.sources.map(s => untLayerDoc(s.layerId))))) {
      state.draft = draft;
      state.page = "setup";
      state.touched = false;
      state.open = new Set();
      state.finds = new Map();
      state.rules = { kind: "", find: "", shown: UNT_FEW, add: null };
      untSay("");
      untDrawSetup();
      $("untBody").scrollTop = 0;
      $("untTitle").focus();
    }
  }

  const untOptions = (all, value) => all.map(([v, word, own]) => `<option value="${h(String(v))}"${String(v) === String(value ?? "") ? " selected" : ""}${own ? ` translate="no"` : ""}>${h(word)}</option>`).join("");
  const untId = key => `unt-${key.replace(/[^\w-]+/g, "-")}`;

  /** One labelled control of the form. `path` is where its value is kept in the description; `key` the control's own name otherwise. */
  function untField(label, path, value, { type = "text", options = null, hint = "", extra = "", data = "" } = {}) {
    const id = untId(path), says = hint ? ` aria-describedby="${id}-hint"` : "";
    const control = options ? `<select id="${id}" data-unt-path="${h(path)}"${says} ${data}>${untOptions(options, value)}</select>`
      : `<input type="${type}" id="${id}" data-unt-path="${h(path)}" value="${h(String(value ?? ""))}" autocomplete="off"${says} ${extra} ${data}>`;
    return `<div class="stacked"><label for="${id}">${label}</label>${control}${hint ? `<span class="hint" id="${id}-hint">${hint}</span>` : ""}</div>`;
  }
  const untCheck = (label, path, on, data = "") => `<label class="check"><input type="checkbox" id="${untId(path)}" data-unt-path="${h(path)}"${on ? " checked" : ""} ${data}> <span>${label}</span></label>`;
  const untDetails = (key, summary, inner) => `<details data-unt-details="${h(key)}"${unt.open.has(key) ? " open" : ""}><summary id="unt-sum-${h(key)}">${summary}</summary><div>${unt.open.has(key) ? inner() : ""}</div></details>`;
  /** `whole` is the button's words where it takes a whole part of the form away. */
  const untDrop = (what, i, name, after, whole = "") => `<button type="button" class="tiny ${whole ? "danger" : "ghost"}" data-unt-drop="${what}" data-i="${i}" data-after="${after}" data-name="${h(name || "")}">${whole || "Remove"}<span class="sr-only"> <bdi translate="no">${h(name || "")}</bdi></span></button>`;
  const untMuted = inner => `<span class="untcount">${inner}</span>`;

  /** The distance at which two ends are one place, in the unit of the layers' coordinate system. */
  function untTolerance(path, value) {
    const unit = unt.unit, word = UNT_DISTANCES[unit?.name], size = Number(value) * (unit?.metres || 0);
    return untField(word || "Distance at which two ends count as connected", path, untPlain(value), { type: "number", extra: `min="0" step="any"`,
      hint: unit?.name === "degrees" && size > 0 ? `About ${untShort(size)} metres.` : word ? "" : "In the units of the layers' coordinate system." });
  }
  const untShort = v => Number(v.toPrecision(2)).toLocaleString(undefined, { maximumFractionDigits: 6 });

  const untFieldOptions = (id, test, none) => [["", none], ...untFieldsOf(id).filter(test).map(f => [f.name, f.alias || f.name, true])];
  const untWholeField = f => /Integer/.test(f.type) && !/OID/.test(f.type);
  const untNumberField = f => /Integer|Double|Single/.test(f.type) && !/OID/.test(f.type);
  const untTextField = f => /String/.test(f.type);

  /** Draws the form again where it was: the same scroll, and the focus on the control named, or on the one that had it. */
  function untDrawSetup(focus = null) {
    const d = unt.draft, body = $("untBody"), top = body.scrollTop, on = document.activeElement, had = focus || (on?.id?.startsWith("unt-") ? on.id : null);
    untDue = null;
    // What is being typed is not a change yet: it is kept, and so is the place in it.
    const typing = !focus && had && on.tagName === "INPUT" && /^(text|number|search)$/.test(on.type) ? { value: on.value, start: on.type === "number" ? null : on.selectionStart, end: on.type === "number" ? null : on.selectionEnd } : null;
    $("untDialog").classList.add("wide");
    $("untTitle").textContent = unt.definition ? "Change the set-up" : "Set up a network";
    const usable = unt.layers.filter(l => !l.own && !d.sources.some(s => s.layerId === l.id && s.usage === "subnetLine"));
    const parts = [["unt-roles", "Layers", d.sources.filter(s => s.usage !== "subnetLine").length], ...(d.trace ? [] : [["unt-terminals", "Terminals", d.terminalConfigurations.filter(c => c.id > 0).length]]),
      ["unt-attributes", "Attributes", d.attributes.filter(a => !a.usage || a.usage === "none").length], ...(d.trace ? [] : [["unt-tiers", "Tiers", d.tiers.length], ["unt-rules", "Rules", d.rules.length]])];
    body.innerHTML = `
      <nav class="untjump" aria-label="Parts of the set-up">${parts.map(([to, word, n]) => `<button type="button" class="linkbtn" data-unt-jump="${to}" id="unt-jump-${to.slice(4)}"><span>${word}</span> <span class="untcount">${num(n)}</span></button>`).join("")}</nav>
      ${unt.definition ? `<p class="hint">Saving a change turns the network off. Turn it on again to use the new set-up.</p>` : `
      <fieldset class="untkind"><legend>Kind of network</legend>
        <label class="check"><input type="radio" name="untKind" id="unt-kind-utility" value="utility"${d.trace ? "" : " checked"}> <span><b>Utility network</b><br><span class="hint">Devices with terminals, containers, subnetworks and rules: electricity, gas, water.</span></span></label>
        <label class="check"><input type="radio" name="untKind" id="unt-kind-trace" value="trace"${d.trace ? " checked" : ""}> <span><b>Trace network</b><br><span class="hint">Lines and junctions with a direction: rivers, railways.</span></span></label></fieldset>`}
      ${untField("Name", "name", d.name, { extra: `maxlength="128"` })}
      ${untTolerance("tolerance", d.tolerance)}
      <h4 id="unt-roles" tabindex="-1">Layers</h4>
      <div class="untlayers">${usable.map(l => untDrawLayer(l, d)).join("")}</div>
      ${d.trace ? "" : untDrawTerminals(d)}
      ${untDrawAttributes(d)}
      ${d.trace ? "" : untDrawTiers(d) + untDrawRules(d)}`;
    if (!$("untSave")) $("untActions").innerHTML = `<button type="button" class="ghost" id="untBack">Back</button> <button type="button" class="primary" id="untSave">${unt.definition ? "Save the set-up" : "Set up the network"}</button>`;
    body.scrollTop = top;
    const at = had && $(had);
    if (!at) return;
    at.focus({ preventScroll: !focus });
    if (typing && at.tagName === "INPUT") { at.value = typing.value; if (typing.start !== null) at.setSelectionRange(typing.start, typing.end); }
  }

  function untDrawLayer(l, d) {
    const roles = untRoles(l, d.trace), i = d.sources.findIndex(s => s.layerId === l.id), s = d.sources[i];
    const id = `unt-role-${l.id}`;
    if (!roles.length) return `<div class="untlayer"><p><bdi translate="no">${h(l.name)}</bdi> <span class="hint">It cannot take part in this kind of network.</span></p></div>`;
    return `<div class="untlayer"><div class="stacked"><label for="${id}"><bdi translate="no">${h(l.name)}</bdi></label>
        <select id="${id}" data-unt-role="${l.id}" aria-describedby="${id}-hint">${untOptions([["", "Not in the network"], ...roles.map(r => [r, UNT_USAGE[r][0]])], s?.usage)}</select>
        <span class="hint" id="${id}-hint">${s ? UNT_USAGE[s.usage][1] : ""}</span></div>
      ${s ? untDetails(`layer-${l.id}`, `Fields and asset types<span class="sr-only"> <bdi translate="no">${h(l.name)}</bdi></span>`, () => untDrawSource(s, i, d)) : ""}</div>`;
  }

  function untDrawSource(s, i, d) {
    const at = `sources.${i}`, flows = d.domainNetworks.filter(x => !x.structure), many = untKindsOf(s);
    return `<div class="untpair">${untField("Asset group field", `${at}.groupField`, s.groupField, { options: untFieldOptions(s.layerId, untWholeField, "None"), data: `data-kinds="${i}"` })}
        ${untField("Asset type field", `${at}.typeField`, s.typeField, { options: untFieldOptions(s.layerId, untWholeField, "None"), data: `data-kinds="${i}"` })}</div>
      ${flows.length > 1 && !untIsStructure(s.usage) ? untField("Domain network", `${at}.domainNetworkId`, s.domainNetworkId, { options: flows.map(x => [x.id, x.alias || x.name, true]), data: `data-as="number"` }) : ""}
      ${s.usage === "line" && !d.trace ? `<div class="untpair">${untField("Field of the terminal at its start", `${at}.fromTerminalField`, s.fromTerminalField, { options: untFieldOptions(s.layerId, untWholeField, "None") })}
        ${untField("Field of the terminal at its end", `${at}.toTerminalField`, s.toTerminalField, { options: untFieldOptions(s.layerId, untWholeField, "None") })}</div>` : ""}
      ${s.usage === "line" && d.trace ? untField("Field of the flow direction", `${at}.flowField`, s.flowField, { options: untFieldOptions(s.layerId, untWholeField, "Every line flows as it was drawn"), hint: "1 flows as the line was drawn, 2 against it. Any other value is unknown." }) : ""}
      ${s.usage === "device" || s.usage === "junctionObject" ? untField("Field of the terminal path", `${at}.pathField`, s.pathField, { options: untFieldOptions(s.layerId, untTextField, "None"), hint: "It says which terminals of a device are joined, when that can change." }) : ""}
      ${d.trace ? "" : `<h5>Asset types</h5><p class="hint">${many.length > 1 || s.groupField || s.typeField ? "Every asset group and asset type found in the layer." : "Without the two fields, all features of the layer are of one asset type."}</p>
      ${many.length > 20 ? `<div class="stacked"><label for="unt-find-${i}">Find an asset type</label><input type="search" id="unt-find-${i}" data-unt-find="${i}" value="${h(unt.finds.get(s.sourceId) || "")}" autocomplete="off"></div>` : ""}
      <div id="unt-kinds-${i}">${untDrawKinds(s, i, d)}</div><p class="hint">Network categories are names of yours, with commas between them. Isolation and tiers can stop at a category, for example Shut-off valve.</p>`}`;
  }

  /** The asset types of a layer, a row for each: one line that says what is set, and its fields when it is opened. */
  function untDrawKinds(s, i, d) {
    const at = `sources.${i}`, many = untKindsOf(s), sought = many.length > 20 ? unt.finds.get(s.sourceId) || "" : "";
    const sets = [["0", "One terminal"], ...d.terminalConfigurations.filter(c => c.id > 0).map(c => [c.id, c.name || "—", true])];
    const role = !untIsEdge(s.usage);
    // A name the layer gives is the layer's; a code without one is named here.
    const own = untNames(s, unt.docs.get(s.layerId) || {});
    const here = many.filter(k => untMatches(`${k.name} ${untList(k.of.categories).join(" ")}`, sought));
    if (!here.length) return `<p class="hint">No asset type has such a name.</p>`;
    return `<ul class="untkinds">${here.map(k => {
        const g = s.groups.findIndex(x => x.code === k.group), t = s.groups[g].types.findIndex(x => x.code === k.type), p = `${at}.groups.${g}.types.${t}`, name = k.name || "All features";
        const fields = () => `<div class="untpair">
          ${s.groupField && !own.group[k.group] && t === 0 ? untField("Asset group name", `${at}.groups.${g}.name`, s.groups[g].name, { extra: `maxlength="64"` }) : ""}
          ${s.typeField && !(own.type[k.group] || own.type["*"] || {})[k.type] ? untField("Asset type name", `${p}.name`, k.of.name, { extra: `maxlength="64"` }) : ""}
          ${untIsJunction(s.usage) && sets.length > 1 ? untField("Terminal configuration", `${p}.terminalConfigurationId`, k.of.terminalConfigurationId || 0, { options: sets, data: `data-as="number"` }) : ""}
          ${role ? untField("Association role", `${p}.role`, k.of.role || "none", { options: [["none", "None"], ["container", "Container (holds others)"], ["structure", "Structure (carries others)"]] }) : ""}
          ${untField("Network categories", `${p}.categories`, untList(k.of.categories).join(", "), { data: `data-as="list"` })}</div>
          ${s.usage === "line" ? untCheck("Others may connect along it, not only at its ends", `${p}.connectsAnywhere`, k.of.connectsAnywhere) : ""}`;
        const word = `<b${k.name ? ` translate="no"` : ""}>${h(name)}</b>`;
        if (many.length === 1) return `<li><div role="group" aria-labelledby="unt-kind-${i}-${g}-${t}"><div id="unt-kind-${i}-${g}-${t}">${word}</div>${fields()}</div></li>`;
        const set = untIsJunction(s.usage) && d.terminalConfigurations.find(c => c.id > 0 && c.id === k.of.terminalConfigurationId);
        const about = [set ? `<bdi translate="no">${h(set.name || "—")}</bdi>` : "", role && k.of.role === "container" ? "<span>Container</span>" : role && k.of.role === "structure" ? "<span>Structure</span>" : "",
          untList(k.of.categories).length ? `<bdi translate="no">${h(k.of.categories.join(", "))}</bdi>` : ""].filter(Boolean).join(" · ");
        return `<li>${untDetails(`kind-${s.sourceId}-${k.group}-${k.type}`, `${word}${about ? ` ${untMuted(about)}` : ""}`, fields)}</li>`;
      }).join("")}</ul>`;
  }

  function untDrawTerminals(d) {
    const sets = d.terminalConfigurations.map((c, i) => [c, i]).filter(([c]) => c.id > 0);
    return `<h4 id="unt-terminals" tabindex="-1">Terminal configurations</h4>
      <p class="hint">A device with sides that differ has terminals: the high side and the low side of a transformer. A line then says which one it is on.</p>
      ${sets.map(([c, i]) => untDetails(`set-${c.id}`, `<bdi translate="no">${h(c.name || "")}</bdi> ${untMuted(`Terminals: ${num(c.terminals.length)}`)}`, () => {
        const p = `terminalConfigurations.${i}`;
        return `${untField("Name", `${p}.name`, c.name, { extra: `maxlength="64"` })}
          ${untCheck("The flow passes only from an upstream terminal to the others", `${p}.directional`, c.directional)}
          <ul class="untrows">${c.terminals.map((t, j) => `<li>${untField("Terminal", `${p}.terminals.${j}.name`, t.name, { extra: `maxlength="64"` })}
            ${untCheck("Upstream", `${p}.terminals.${j}.upstream`, t.upstream)}${untDrop("terminal", `${i}.${j}`, t.name, `terminal-add-${i}`)}</li>`).join("")}</ul>
          <button type="button" class="tiny" id="unt-terminal-add-${i}" data-unt-add="terminal" data-i="${i}">Add a terminal</button>
          ${c.terminals.length > 1 ? `<h5>Paths</h5><p class="hint">Which terminals are joined inside the device. Without paths, all of them are.</p>
          <ul class="untrows">${untList(c.paths).map((x, j) => `<li>${untField("Path", `${p}.paths.${j}.name`, x.name, { extra: `maxlength="64"` })}
            <fieldset><legend>Joined</legend>${c.terminals.flatMap((a, m) => c.terminals.slice(m + 1).map(b => {
              const on = !x.pairs || x.pairs.some(q => q.includes(a.id) && q.includes(b.id));
              return `<label class="check"><input type="checkbox" id="unt-pair-${i}-${j}-${a.id}-${b.id}" data-unt-pair="${i}.${j}.${a.id}.${b.id}"${on ? " checked" : ""}> <span><bdi translate="no">${h(a.name || "—")} – ${h(b.name || "—")}</bdi></span></label>`;
            })).join("")}</fieldset>${untDrop("path", `${i}.${j}`, x.name, `path-add-${i}`)}</li>`).join("")}</ul>
          <button type="button" class="tiny" id="unt-path-add-${i}" data-unt-add="path" data-i="${i}">Add a path</button>
          ${untList(c.paths).length ? untField("Path of a device that names none", `${p}.defaultPath`, c.defaultPath || "All", { options: [["All", "All terminals joined"], ...c.paths.filter(x => x.name && x.name !== "All").map(x => [x.name, x.name, true])] }) : ""}` : ""}
          <p>${untDrop("set", i, c.name, "terminals", "Remove this terminal configuration")}</p>`;
      })).join("")}
      <button type="button" class="tiny" id="unt-set-add" data-unt-add="set">Add a terminal configuration</button>`;
  }

  function untDrawAttributes(d) {
    const own = d.attributes.map((a, i) => [a, i]).filter(([a]) => !a.usage || a.usage === "none");
    return `<h4 id="unt-attributes" tabindex="-1">Network attributes</h4>
      <p class="hint">Values a trace can read on its way: whether a switch is open, the voltage, the load. A length is always there.</p>
      ${own.map(([a, i]) => untDetails(`attribute-${a.id}`, `<bdi translate="no">${h(a.name || "")}</bdi>`, () => `
        ${untField("Name", `attributes.${i}.name`, a.name, { extra: `maxlength="64"` })}
        <div class="untpair">${d.sources.filter(s => s.usage !== "subnetLine").map(s => {
          const id = `unt-attribute-${a.id}-${s.sourceId}`, l = unt.layers.find(x => x.id === s.layerId), said = untList(a.fields).find(f => f.sourceId === s.sourceId)?.field || "";
          return `<div class="stacked"><label for="${id}"><bdi translate="no">${h(l?.name || String(s.layerId))}</bdi></label><select id="${id}" data-unt-attribute="${i}.${s.sourceId}">${untOptions(untFieldOptions(s.layerId, untNumberField, "Not on this layer"), untFieldsOf(s.layerId).find(f => untSame(f.name, said))?.name || said)}</select></div>`;
        }).join("")}</div>
        <p>${untDrop("attribute", i, a.name, "attributes", "Remove this network attribute")}</p>`)).join("")}
      <button type="button" class="tiny" id="unt-attribute-add" data-unt-add="attribute">Add a network attribute</button>`;
  }

  function untDrawTiers(d) {
    const flows = d.domainNetworks.filter(x => !x.structure);
    const named = [...d.attributes.filter(a => a.name && !["sourceId", "terminalId", "positionFrom", "positionTo"].includes(a.usage)).map(a => [`a:${a.name}`, a.name, true])];
    const categories = [...new Set(d.sources.flatMap(untKindsOf).flatMap(k => untList(k.of.categories)))].sort().map(c => [`c:${c}`, c, true]);
    return `<h4 id="unt-tiers" tabindex="-1">Tiers</h4>
      <p class="hint">A tier is a level of the network, such as medium voltage. A subnetwork is everything one controller feeds in that tier.</p>
      ${d.tiers.map((t, i) => untDetails(`tier-${t.id}-${t.domainNetworkId}`, `<bdi translate="no">${h(t.name || "")}</bdi>`, () => {
        const p = `tiers.${i}`, how = t.subnetworkDefinition?.traceConfiguration || {}, may = untList(t.subnetworkDefinition?.controllers), q = `${p}.subnetworkDefinition.traceConfiguration`;
        const devices = d.sources.filter(s => ["device", "junctionObject"].includes(s.usage) && s.domainNetworkId === t.domainNetworkId).flatMap(s => untKindsOf(s).map(k => ({ ...k, layer: unt.layers.find(l => l.id === s.layerId)?.name || "" })));
        return `<div class="untpair">${untField("Name", `${p}.name`, t.name, { extra: `maxlength="64"` })}
            ${untField("Rank", `${p}.rank`, t.rank, { type: "number", extra: `min="1" step="1"`, data: `data-as="number"`, hint: "1 is nearest to where the flow begins." })}</div>
          ${flows.length > 1 ? untField("Domain network", `${p}.domainNetworkId`, t.domainNetworkId, { options: flows.map(x => [x.id, x.alias || x.name, true]), data: `data-as="number" data-redraw` }) : ""}
          ${untCheck("Mesh: two places may be joined in more than one way", `${p}.mesh`, t.mesh)}
          <h5>A subnetwork stops where</h5>
          <ul class="untrows">${untList(how.conditionBarriers).map((c, j) => `<li class="untcondition">${untField("Network attribute or category", `${p}.what.${j}`, `${c.type === "category" ? "c" : "a"}:${c.type === "category" ? c.value : c.name}`,
              { options: [["", "Choose one"], ...named, ...categories, ...(c.name && !named.some(x => untSame(x[0], `a:${c.name}`)) && c.type !== "category" ? [[`a:${c.name}`, c.name, true]] : [])], data: `data-unt-what="${i}.${j}"` })}
            ${c.type === "category" ? "" : `${untField("Comparison", `${q}.conditionBarriers.${j}.operator`, c.operator, { options: Object.entries(UNT_OPERATORS) })}
            ${c.isSpecificValue === false ? "" : untValueField(d, c, `${q}.conditionBarriers.${j}.value`)}`}
            ${j < how.conditionBarriers.length - 1 ? untField("And then", `${q}.conditionBarriers.${j}.combineUsingOr`, c.combineUsingOr ? "true" : "", { options: [["true", "or"], ["", "and"]], data: `data-as="flag"` }) : ""}
            ${untDrop("barrier", `${i}.${j}`, c.type === "category" ? c.value : c.name, `barrier-add-${i}`)}</li>`).join("")}</ul>
          <button type="button" class="tiny" id="unt-barrier-add-${i}" data-unt-add="barrier" data-i="${i}">Add a condition</button>
          <h5>Totals of each subnetwork</h5>
          <ul class="untrows">${untList(how.functions).map((f, j) => `<li class="untcondition">${untField("Function", `${q}.functions.${j}.functionType`, f.functionType, { options: Object.entries(UNT_FUNCTIONS) })}
            ${untField("Network attribute", `${q}.functions.${j}.networkAttributeName`, f.networkAttributeName, { options: [["", "Choose one"], ...named.map(x => [x[1], x[1], true])] })}
            ${untDrop("total", `${i}.${j}`, f.networkAttributeName, `total-add-${i}`)}</li>`).join("")}</ul>
          <button type="button" class="tiny" id="unt-total-add-${i}" data-unt-add="total" data-i="${i}">Add a total</button>
          <fieldset class="untmay"><legend>Asset types that may be its controllers</legend>${devices.length ? `<p class="hint">With none chosen, any device may be.</p>${devices.map(k =>
            `<label class="check"><input type="checkbox" id="unt-may-${i}-${k.group}-${k.type}" data-unt-may="${i}.${k.group}.${k.type}"${may.some(x => x[0] === k.group && x[1] === k.type) ? " checked" : ""}> <span><bdi translate="no">${h(k.name || k.layer)}</bdi></span></label>`).join("")}` : `<p class="hint">Give a layer the role Device first.</p>`}</fieldset>
          <p>${untDrop("tier", i, t.name, "tiers", "Remove this tier")}</p>`;
      })).join("")}
      <button type="button" class="tiny" id="unt-tier-add" data-unt-add="tier">Add a tier</button>
      ${flows.map(x => { const i = d.domainNetworks.indexOf(x); return untCheck(flows.length > 1 ? `Controllers are sinks, the flow ends there: <bdi translate="no">${h(x.alias || x.name)}</bdi>` : "Controllers are sinks: the flow ends there, as in a sewer", `domainNetworks.${i}.sink`, x.sink); }).join("")}`;
  }

  /** The value a condition compares with: chosen by name where the attribute's fields name their values. */
  function untValueField(d, c, path) {
    const names = untValueNames(d, c.name, unt.fields);
    if (!names.size) return untField("Value", path, c.value, { type: "number", extra: `step="any"`, data: `data-as="number"` });
    const said = String(c.value ?? "");
    return untField("Value", path, said, { options: [["", "Choose one"], ...[...names].map(([v, n]) => [v, n, true]), ...(said && !names.has(Number(said)) ? [[said, said, true]] : [])], data: `data-as="number"` });
  }

  /** Says a side of a rule in words: its layer, its kind and its terminal. Thousands of rules name the same few hundred sides. */
  function untSideNames(d) {
    const kinds = new Map(d.sources.flatMap(s => untKindsOf(s).map(k => [`${s.sourceId}/${k.group}/${k.type}`, { name: k.name || unt.layers.find(l => l.id === s.layerId)?.name || "", set: d.terminalConfigurations.find(c => c.id === k.of.terminalConfigurationId) }])));
    return side => {
      const k = kinds.get(`${side.sourceId}/${side.group}/${side.type}`), terminal = k?.set && k.set.terminals.length > 1 ? k.set.terminals.find(t => t.id === side.terminal)?.name : "";
      return [k?.name, terminal].filter(Boolean).join(", ");
    };
  }

  function untDrawRules(d) {
    const r = unt.rules;
    return `<h4 id="unt-rules" tabindex="-1">Rules</h4>
      <p class="hint">What may connect to what. Where there is no rule of a kind, everything of that kind may connect. Two features that no rule allows are an error when the network is validated.</p>
      ${d.rules.length > 0 ? `<div class="untpair"><div class="stacked"><label for="unt-rule-filter">Show</label><select id="unt-rule-filter">${untOptions([["", "All rules"], ...Object.entries(UNT_RULES)], r.kind)}</select></div>
        <div class="stacked"><label for="unt-rule-find">Find by name</label><input type="search" id="unt-rule-find" value="${h(r.find)}" autocomplete="off"></div></div>
      <div id="unt-rule-list">${untDrawRuleList(d)}</div>` : ""}
      ${r.add ? untDrawRuleForm(d) : `<button type="button" class="tiny" id="unt-rule-add" data-unt-add="rule">Add a rule</button>`}`;
  }

  function untDrawRuleList(d) {
    const r = unt.rules, name = untSideNames(d), words = x => [name(x.from), name(x.to)].join(" – ");
    const all = d.rules.map((x, i) => [x, i]).filter(([x]) => (!r.kind || x.kind === r.kind) && (!r.find || untMatches(`${words(x)} ${x.via ? name(x.via) : ""}`, r.find))), here = all.length > UNT_PAGE ? all.slice(0, r.shown) : all;
    if (!all.length && r.find) return `<p class="hint">No rule has such a name.</p>`;
    return `<p class="hint">Rules: ${num(all.length)}</p>
      <ul class="untlist">${here.map(([x, i], n) => `<li id="unt-r${n}" tabindex="-1"><span><span class="hint">${UNT_RULES[x.kind]}</span><br><bdi translate="no">${h(words(x))}</bdi>${x.via ? `<br><span class="hint">through <bdi translate="no">${h(name(x.via))}</bdi></span>` : ""}</span>${untDrop("rule", i, words(x), "rules")}</li>`).join("")}</ul>
      ${all.length > here.length ? `<button type="button" class="tiny" id="unt-more-rules">Show more</button>` : ""}`;
  }

  /** Which kinds may be on each side of a rule. */
  const UNT_SIDES = {
    junctionEdge: [["Line", untIsEdge], ["Point", untIsJunction]], edgeJunctionEdge: [["First line", untIsEdge], ["Second line", untIsEdge], ["Through", untIsJunction]],
    junctionJunction: [["First", untIsJunction], ["Second", untIsJunction]],
    containment: [["Holds", (u, k) => k.of.role === "container"], ["Is held", (u, k) => k.of.role !== "structure"]],
    attachment: [["Carries", (u, k) => k.of.role === "structure"], ["Is carried", (u, k) => k.of.role !== "structure"]],
  };

  function untDrawRuleForm(d) {
    const add = unt.rules.add;
    const sides = UNT_SIDES[add.kind].map(([label, test], n) => {
      const kinds = d.sources.filter(s => s.usage !== "subnetLine").flatMap(s => untKindsOf(s).filter(k => test(s.usage, k)).map(k => ({ ...k, s })));
      const value = add.sides[n] || "", [src, group, type] = value.split("/").map(Number), picked = kinds.find(k => k.s.sourceId === src && k.group === group && k.type === type);
      const set = picked && d.terminalConfigurations.find(c => c.id === picked.of.terminalConfigurationId);
      const optional = n === 2, layers = [...new Set(kinds.map(k => k.s))];
      return `<div class="stacked"><label for="unt-side-${n}">${label}</label><select id="unt-side-${n}" data-unt-side="${n}"><option value="">${optional ? "Nothing: they meet directly" : kinds.length ? "Choose an asset type" : "No layer has such an asset type"}</option>
        ${layers.map(s => `<optgroup label="${h(unt.layers.find(l => l.id === s.layerId)?.name || "")}">${kinds.filter(k => k.s === s).map(k => { const v = `${s.sourceId}/${k.group}/${k.type}`; return `<option value="${v}"${v === value ? " selected" : ""}${k.name ? ` translate="no"` : ""}>${h(k.name || "All features")}</option>`; }).join("")}</optgroup>`).join("")}</select></div>
        ${set && set.terminals.length > 1 && ["junctionEdge", "junctionJunction"].includes(add.kind) ? `<div class="stacked"><label for="unt-side-terminal-${n}">Terminal</label><select id="unt-side-terminal-${n}" data-unt-side-terminal="${n}">${untOptions([["", "Every terminal"], ...set.terminals.map(t => [t.id, t.name || "—", true])], add.terminals[n])}</select></div>` : ""}`;
    });
    return `<div class="untform" role="group" aria-label="New rule"><div class="stacked"><label for="unt-rule-kind">What the rule is about</label><select id="unt-rule-kind">${untOptions(Object.entries(UNT_RULES), add.kind)}</select></div>
      ${sides.join("")}${["containment", "attachment"].includes(add.kind) ? `<p class="hint">Which asset types hold or carry others is set under Fields and asset types, as Association role.</p>` : ""}
      <div class="row"><button type="button" class="tiny primary" id="unt-rule-keep">Add rule</button><button type="button" class="tiny" id="unt-rule-cancel">Cancel</button></div></div>`;
  }

  /** The rules one filled form stands for: a side with several terminals and none named is a rule for each. */
  function untKeepRule() {
    const d = unt.draft, add = unt.rules.add, sides = UNT_SIDES[add.kind];
    const lacks = sides.findIndex((x, n) => n < 2 && !add.sides[n]);
    if (lacks >= 0) { untSay("Choose an asset type for each side.", true); $(`unt-side-${lacks}`).focus(); return; }
    const read = n => {
      if (!add.sides[n]) return [null];
      const [sourceId, group, type] = add.sides[n].split("/").map(Number), of = untKindsOf(d.sources.find(s => s.sourceId === sourceId)).find(k => k.group === group && k.type === type)?.of;
      const set = d.terminalConfigurations.find(c => c.id === of?.terminalConfigurationId), many = set && set.terminals.length > 1 && ["junctionEdge", "junctionJunction"].includes(add.kind);
      return (many ? (add.terminals[n] ? [Number(add.terminals[n])] : set.terminals.map(t => t.id)) : [1]).map(terminal => ({ sourceId, group, type, terminal }));
    };
    const same = (a, b) => JSON.stringify(a || null) === JSON.stringify(b || null), key = s => s && { sourceId: s.sourceId, group: s.group, type: s.type, terminal: s.terminal };
    let made = 0;
    for (const from of read(0)) for (const to of read(1)) for (const via of sides.length > 2 ? read(2) : [null]) {
      if (d.rules.some(r => r.kind === add.kind && same(key(r.from), from) && same(key(r.to), to) && same(key(r.via), via))) continue;
      d.rules.push({ kind: add.kind, from, to, ...(via ? { via } : {}) });
      made++;
    }
    unt.touched = true;
    if (!made) { untSay("There is such a rule already.", true); return; }
    unt.rules.add = null;
    unt.rules.kind = unt.rules.find = "";
    untDrawSetup("unt-rule-add");
    untSay(made === 1 ? "The rule was added." : `${num(made)} rules were added.`);
  }

  const untAdds = {
    set: d => { const id = untNext(d.terminalConfigurations.map(c => c.id), 1), first = untNext(d.terminalConfigurations.flatMap(c => c.terminals.map(t => t.id)), 2);
      d.terminalConfigurations.push({ id, name: "", directional: false, terminals: [{ id: first, name: "", upstream: true }, { id: first + 1, name: "", upstream: false }], paths: [] });
      return [`set-${id}`, `terminalConfigurations.${d.terminalConfigurations.length - 1}.name`]; },
    terminal: (d, i) => { const c = d.terminalConfigurations[i]; c.terminals.push({ id: untNext(d.terminalConfigurations.flatMap(x => x.terminals.map(t => t.id)), 2), name: "", upstream: false }); return [null, `terminalConfigurations.${i}.terminals.${c.terminals.length - 1}.name`]; },
    path: (d, i) => { const c = d.terminalConfigurations[i]; c.paths = untList(c.paths); c.paths.push({ id: untNext(d.terminalConfigurations.flatMap(x => untList(x.paths).map(t => t.id)), 1), name: "", pairs: [] }); return [null, `terminalConfigurations.${i}.paths.${c.paths.length - 1}.name`]; },
    attribute: d => { const id = untNext(d.attributes.map(a => a.id), 1); d.attributes.push({ id, name: "", whole: false, usage: "none", apportionable: false, fields: [] }); return [`attribute-${id}`, `attributes.${d.attributes.length - 1}.name`]; },
    tier: d => { const id = untNext(d.tiers.map(t => t.id), 1), domain = d.domainNetworks.find(x => !x.structure).id;
      d.tiers.push({ id, name: "", rank: untNext(d.tiers.map(t => t.rank), 1), domainNetworkId: domain, mesh: false, subnetworkDefinition: { traceConfiguration: { conditionBarriers: [], functions: [] }, controllers: [], lines: [] } });
      return [`tier-${id}-${domain}`, `tiers.${d.tiers.length - 1}.name`]; },
    barrier: (d, i) => { const how = untHow(d.tiers[i]), last = how.conditionBarriers[how.conditionBarriers.length - 1]; if (last) last.combineUsingOr = true;
      how.conditionBarriers.push({ name: "", type: "networkAttribute", operator: "equal", value: "", combineUsingOr: false, isSpecificValue: true }); return [null, `tiers.${i}.what.${how.conditionBarriers.length - 1}`]; },
    total: (d, i) => { const how = untHow(d.tiers[i]); how.functions.push({ functionType: "add", networkAttributeName: "", conditions: [] }); return [null, `tiers.${i}.subnetworkDefinition.traceConfiguration.functions.${how.functions.length - 1}.functionType`]; },
  };

  /** A tier's trace configuration, made where it has none. */
  function untHow(t) {
    t.subnetworkDefinition = t.subnetworkDefinition || {};
    const how = t.subnetworkDefinition.traceConfiguration = t.subnetworkDefinition.traceConfiguration || {};
    how.conditionBarriers = untList(how.conditionBarriers);
    how.functions = untList(how.functions);
    return how;
  }

  function untAdd(what, i) {
    const d = unt.draft;
    untSay("");
    unt.touched = true;
    if (what === "rule") { unt.rules.add = { kind: "junctionEdge", sides: [], terminals: [] }; untDrawSetup("unt-rule-kind"); return; }
    const [open, path] = untAdds[what](d, Number(i));
    if (open) unt.open.add(open);
    untDrawSetup(untId(path));
  }

  async function untDropped(button) {
    const { untDrop: what, i: at, after } = button.dataset, state = unt, d = unt.draft, [i, j] = String(at).split(".").map(Number);
    // Its name as it is now: the button may have been drawn before it was typed.
    const name = ({ set: () => d.terminalConfigurations[i], terminal: () => d.terminalConfigurations[i].terminals[j], path: () => d.terminalConfigurations[i].paths[j], attribute: () => d.attributes[i], tier: () => d.tiers[i] })[what]?.().name || button.dataset.name;
    const beside = () => [...document.querySelectorAll(`#untBody [data-unt-drop="${what}"]`)].filter(b => j === undefined || b.dataset.i.startsWith(`${i}.`));
    const place = beside().indexOf(button), rules = d.rules.length;
    untSay("");
    if (what === "set") {
      const uses = untTakeSet(d, i, true);
      if ((uses.kinds || uses.rules) && !await askServerConfirm({ title: "Remove the terminal configuration?",
        body: `Asset types that use it: ${num(uses.kinds)}. They will have one terminal. Rules that name its terminals: ${num(uses.rules)}. They are removed too.`, action: "Remove" })) return;
      if (unt !== state || unt.draft !== d) return;
      untTakeSet(d, i);
    } else if (what === "attribute") {
      const uses = untTakeAttribute(d, i, true);
      if (uses && !await askServerConfirm({ title: "Remove the network attribute?", body: `Tiers that use it: ${num(uses)}. Their conditions and totals that read it are removed too.`, action: "Remove" })) return;
      if (unt !== state || unt.draft !== d) return;
      untTakeAttribute(d, i);
    } else if (what === "terminal") {
      const [t] = d.terminalConfigurations[i].terminals.splice(j, 1);
      for (const p of untList(d.terminalConfigurations[i].paths)) if (p.pairs) p.pairs = p.pairs.filter(x => !x.includes(t.id));
      d.rules = d.rules.filter(r => ![r.from, r.to, r.via].some(s => s && s.terminal === t.id && t.id > 1));
    } else if (what === "path") d.terminalConfigurations[i].paths.splice(j, 1);
    else if (what === "tier") d.tiers.splice(i, 1);
    else if (what === "barrier") untHow(d.tiers[i]).conditionBarriers.splice(j, 1);
    else if (what === "total") untHow(d.tiers[i]).functions.splice(j, 1);
    else if (what === "rule") d.rules.splice(i, 1);
    unt.touched = true;
    const gone = what === "rule" ? 0 : rules - d.rules.length;
    untDrawSetup();
    // The next of the row's kind takes the keyboard, so that several are removed one after another; a whole part's heading otherwise.
    const left = ["set", "attribute", "tier"].includes(what) ? [] : beside();
    (left[place] || left[place - 1] || $(`unt-${after}`))?.focus();
    untSay(!name ? "Removed." : gone ? `Removed: ${name}. Rules removed with it: ${num(gone)}.` : `Removed: ${name}.`);
  }

  /** Puts a control's value where its path says, making the objects on the way. */
  function untPutAt(path, value) {
    const parts = path.split("."), last = parts.pop();
    let at = unt.draft;
    for (const p of parts) at = at[p] = at[p] ?? {};
    if (value === undefined) delete at[last]; else at[last] = value;
  }

  function untRead(t) {
    if (t.type === "checkbox") return t.checked;
    if (t.dataset.as === "number") return t.value === "" ? "" : Number(t.value);
    if (t.dataset.as === "flag") return t.value === "true";
    if (t.dataset.as === "list") return [...new Set(t.value.split(",").map(x => x.trim()).filter(Boolean))];
    if (t.type === "number") return t.value === "" ? "" : Number(t.value);
    return t.tagName === "SELECT" && t.value === "" ? undefined : t.value;
  }

  async function untChanged(t) {
    const d = unt.draft, state = unt;
    if (t.dataset.untFind !== undefined || t.id === "unt-rule-find") return;
    untSay("");
    if (t.id !== "unt-rule-filter") unt.touched = true;
    if (t.name === "untKind") {
      d.trace = t.value === "trace";
      for (const s of [...d.sources]) {
        const l = unt.layers.find(x => x.id === s.layerId), may = untRoles(l, d.trace);
        const to = may.includes(s.usage) ? s.usage : may[0] || "";
        s.usage = "";
        untPut(d, s.layerId, to, untFieldsOf(s.layerId));
      }
      untDrawSetup(t.id);
    } else if (t.dataset.untRole !== undefined) {
      const id = Number(t.dataset.untRole), role = t.value;
      try {
        await untLayerDoc(id);
        if (unt !== state || unt.draft !== d) return;
        const rules = d.rules.length, there = d.sources.some(s => s.layerId === id), source = untPut(d, id, role, untFieldsOf(id));
        const change = d.rules.length - rules, name = unt.layers.find(l => l.id === id)?.name || "";
        // Its kinds are read where it has none yet: one that was in the network before came back with its own.
        if (source && (!unt.docs.get(id).kindsRead || !untKindsOf(source).some(k => k.name))) await untReadKinds(source);
        if (unt !== state || unt.draft !== d) return;
        if (!source && there) untSay(change ? `${name} is out of the network. Rules removed with it: ${num(-change)}.` : `${name} is out of the network.`);
        else if (source && !there) {
          const lost = untLost(d, id);
          if (lost) untSay(`${name} is in the network again. Rules: ${num(change)}. Rules removed, because they named terminals that were removed meanwhile: ${num(lost)}.`);
          else if (change > 0) untSay(`${name} is in the network again, with what was set before. Rules: ${num(change)}.`);
        }
      } catch (e) { untSay(e.message || String(e), true); }
      if (unt === state && unt.draft === d) untSoon();
    } else if (t.dataset.kinds !== undefined) {
      untPutAt(t.dataset.untPath, untRead(t));
      try { await untReadKinds(d.sources[Number(t.dataset.kinds)]); } catch (e) { untSay(e.message || String(e), true); }
      if (unt === state && unt.draft === d) untSoon();
    } else if (t.dataset.untAttribute) {
      const [i, sourceId] = t.dataset.untAttribute.split(".").map(Number), a = d.attributes[i];
      a.fields = untList(a.fields).filter(f => f.sourceId !== sourceId);
      if (t.value) a.fields.push({ sourceId, field: t.value });
    } else if (t.dataset.untWhat) {
      const [i, j] = t.dataset.untWhat.split(".").map(Number), c = untHow(d.tiers[i]).conditionBarriers[j], [kind, ...rest] = t.value.split(":"), name = rest.join(":");
      if (kind === "c") Object.assign(c, { type: "category", name: "Category", operator: "equal", value: name, isSpecificValue: true });
      else Object.assign(c, { type: "networkAttribute", name, value: "" });
      untSoon();
    } else if (t.dataset.untMay) {
      const [i, group, type] = t.dataset.untMay.split(".").map(Number), of = d.tiers[i].subnetworkDefinition = d.tiers[i].subnetworkDefinition || {};
      of.controllers = untList(of.controllers).filter(x => !(x[0] === group && x[1] === type));
      if (t.checked) of.controllers.push([group, type]);
    } else if (t.dataset.untPair) {
      const [i, j, a, b] = t.dataset.untPair.split(".").map(Number), c = d.terminalConfigurations[i], p = c.paths[j];
      const all = c.terminals.flatMap((x, m) => c.terminals.slice(m + 1).map(y => [x.id, y.id]));
      p.pairs = (p.pairs || all).filter(x => !(x.includes(a) && x.includes(b)));
      if (t.checked) p.pairs.push([a, b]);
    } else if (t.id === "unt-rule-filter") { unt.rules.kind = t.value; unt.rules.shown = UNT_FEW; untSoon(); }
    else if (t.id === "unt-rule-kind") { unt.rules.add = { kind: t.value, sides: [], terminals: [] }; untSoon(); }
    else if (t.dataset.untSide !== undefined) { unt.rules.add.sides[Number(t.dataset.untSide)] = t.value; unt.rules.add.terminals[Number(t.dataset.untSide)] = ""; untSoon(); }
    else if (t.dataset.untSideTerminal !== undefined) unt.rules.add.terminals[Number(t.dataset.untSideTerminal)] = t.value;
    else if (t.dataset.untPath) {
      const named = /^attributes\.(\d+)\.name$/.exec(t.dataset.untPath);
      if (named) untRename(d, Number(named[1]), untRead(t)); else untPutAt(t.dataset.untPath, untRead(t));
      if (/terminalConfigurationId$/.test(t.dataset.untPath)) { const gone = untFitRules(d); if (gone) untSay(`Rules removed, because they named terminals this asset type no longer has: ${num(gone)}.`); }
      // What another part of the form shows by this name, or by this choice, follows it when the control is left.
      if (/\.name$|\.categories$|\.role$|^tolerance$|terminalConfigurationId$/.test(t.dataset.untPath) || t.dataset.redraw !== undefined) untSoon();
    }
  }

  async function untSave(button) {
    const d = unt.draft, state = unt, wrong = untWrong(d, unt.definition);
    if (wrong) {
      const part = wrong.at.split("."), of = part[0] === "terminalConfigurations" ? d.terminalConfigurations[part[1]] : part[0] === "attributes" ? d.attributes[part[1]] : part[0] === "tiers" ? d.tiers[part[1]] : null;
      if (of) unt.open.add(part[0] === "tiers" ? `tier-${of.id}-${of.domainNetworkId}` : part[0] === "attributes" ? `attribute-${of.id}` : `set-${of.id}`);
      if (wrong.open) unt.open.add(wrong.open);
      if (/^terminal-add-/.test(wrong.at)) unt.open.add(`set-${d.terminalConfigurations[Number(wrong.at.slice(13))].id}`);
      untDrawSetup(untId(wrong.at));
      const field = $(untId(wrong.at));
      if (field && /INPUT|SELECT/.test(field.tagName)) { field.setAttribute("aria-invalid", "true"); field.setAttribute("aria-describedby", `${(field.getAttribute("aria-describedby") || "").replace(/\s*untSays/, "")} untSays`.trim()); }
      untSay(wrong.say, true);
      return;
    }
    const before = !!unt.definition, out = untGone(d).filter(g => state.definition?.sources.some(s => s.layerId === g.layerId)), rules = out.reduce((n, g) => n + g.rules, 0);
    if (out.length) {
      const names = out.map(g => unt.layers.find(l => l.id === g.layerId)?.name || String(g.layerId)).join(", ");
      if (!await askServerConfirm({ title: "Save with fewer layers?", body: `Layers that leave the network: ${names}. Rules removed with them: ${num(rules)}. Their features stay.`, action: "Save the set-up" })) return;
      if (unt !== state || unt.draft !== d) return;
    }
    if (!await untDo(button, before ? "Saving the set-up…" : "Setting up the network…", () => untApi(untAdmin(unt), { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ definition: untSend(d, unt.fields) }) }), () => (before ? "The set-up is saved." : "The network is set up."))) return;
    unt.docs.clear();
    if (unt) unt.made = true;
    untReadState();
    await untMain(before ? "Saved. Turn the network on to use the change." : "The network is set up. Turn it on to use it.", "untOn");
  }

  // ---------------------------------------------------------------------------------------------- a network from ArcGIS

  function untImport() {
    unt.page = "import";
    unt.file = { element: null, rules: null, map: new Map() };
    untDrawImport();
    untSay("");
    $("untTitle").focus();
  }

  function untDrawImport(focus = null) {
    const f = unt.file, sources = f.element ? untSources(f.element) : [];
    // The browser's own control keeps the name of the file it holds: it is put back, not drawn anew.
    const held = ["unt-file", "unt-rules-file"].map(id => $(id)).filter(x => x?.files?.length);
    $("untTitle").textContent = "Import from ArcGIS";
    $("untBody").innerHTML = `
      <p class="hint">An ArcGIS utility network describes itself in JSON. Its features come first: publish them in this service, with their GlobalIDs and their asset group and asset type fields.</p>
      <ol class="untsteps"><li>Sign in to the ArcGIS server and open this address in the browser, with the number of the network's layer: <code translate="no">…/FeatureServer/queryDataElements?layers=[0]&amp;f=json</code></li>
        <li>Save the page as a file.</li><li>Choose the file here.</li></ol>
      <div class="stacked"><label for="unt-file">Description of the network</label><input type="file" id="unt-file" accept=".json,application/json" aria-describedby="unt-file-hint">
        <span class="hint" id="unt-file-hint">${f.name ? `Read: <bdi translate="no">${h(f.name)}</bdi>` : ""}</span></div>
      <div class="stacked"><label for="unt-rules-file">Rules (optional)</label><input type="file" id="unt-rules-file" accept=".json,application/json" aria-describedby="unt-rules-file-hint">
        <span class="hint" id="unt-rules-file-hint"><span>Save the answer of a query of the network's rules table in the same way. Without it, everything may connect.</span>${f.rulesName ? ` <span>Read: <bdi translate="no">${h(f.rulesName)}</bdi></span> <span>Rules: ${num(f.rules.length)}</span>` : ""}</span></div>
      ${sources.length ? `<h4 id="unt-map" tabindex="-1">Which layer is which</h4>
      <p class="hint">A layer that is left out takes no part in the network.</p>
      ${sources.filter(s => s.usage !== "subnetLine").map(s => { const id = `unt-map-${s.layerId}`, fits = unt.layers.filter(l => !l.own && untRoles(l, false).includes(s.usage));
        return `<div class="stacked"><label for="${id}"><span>${(UNT_USAGE[s.usage] || ["Layer"])[0]}</span>, <bdi translate="no">${h(s.domain)}</bdi> <span>(layer ${s.layerId})</span></label>
          <select id="${id}" data-unt-map="${s.layerId}" aria-describedby="${id}-hint">${untOptions([["", "Leave out"], ...fits.map(l => [l.id, l.name, true])], f.map.get(s.layerId))}</select>
          <span class="hint" id="${id}-hint" translate="no">${h(s.kinds.slice(0, 5).join(", "))}${s.kinds.length > 5 ? "…" : ""}</span></div>`; }).join("")}` : ""}
      ${untTolerance("importTolerance", untFileTolerance())}
      ${unt.definition ? `<p class="hint">The import replaces the set-up this service has now and turns the network off. Its subnetworks and associations stay.</p>` : ""}`;
    $("untActions").innerHTML = `<button type="button" class="ghost" id="untBack">Back</button> <button type="button" class="primary" id="untTake">Import</button>`;
    for (const x of held) $(x.id)?.replaceWith(x);
    if (focus) $(focus)?.focus();
  }

  /** The distance to import with; the description does not say it. */
  const untFileTolerance = () => unt.file.tolerance ?? unt.definition?.tolerance ?? unt.unit?.tolerance ?? 0.001;

  async function untFile(t) {
    const file = t.files?.[0], f = unt.file, state = unt, rules = t.id === "unt-rules-file";
    if (!file) return;
    let json = null;
    try { json = JSON.parse(await file.text()); } catch { /* said below */ }
    if (unt !== state || unt.file !== f) return;
    const got = json && (rules ? untRuleRows(json) : untElement(json));
    if (!got) {
      untSay(rules ? "The file has no rows of a rules table." : "The file does not describe a utility network. Save what queryDataElements answers for the network's layer.", true);
      t.setAttribute("aria-invalid", "true");
      return;
    }
    t.removeAttribute("aria-invalid");
    unt.touched = true;
    if (rules) { f.rules = got; f.rulesName = file.name; } else {
      f.element = got;
      f.name = file.name;
      f.map = untGuess(untSources(got), unt.layers.filter(l => !l.own));
    }
    untDrawImport(t.id);
    untSay(rules ? "The rules were read." : "The description was read. Check which layer is which.");
  }

  async function untTake(button) {
    const f = unt.file;
    if (!f.element) { untSay("Choose the file with the description first.", true); $("unt-file").focus(); return; }
    if (!(Number(untFileTolerance()) > 0)) { untSay("Enter a distance above zero.", true); $("unt-importTolerance").focus(); return; }
    const used = [...f.map.values()], twice = used.find((v, i) => used.indexOf(v) !== i);
    if (twice !== undefined) { untSay("One layer is chosen twice. Each takes part once.", true); $(`unt-map-${[...f.map].filter(([, v]) => v === twice)[1][0]}`)?.focus(); return; }
    if (!untSources(f.element).some(s => untIsEdge(s.usage) && f.map.has(s.layerId))) { untSay("Choose a layer for at least one kind of line.", true); $("unt-map").focus(); return; }
    if (!await untDo(button, "Importing the network…", () => untApi(untAdmin(unt), { method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ dataElement: f.element, rules: f.rules || undefined, layers: Object.fromEntries(f.map), tolerance: Number(untFileTolerance()) }) }), () => "The network was imported.")) return;
    unt.docs.clear();
    untReadState();
    await untMain("The network was imported. Turn it on to use it.", "untOn");
  }

  // ------------------------------------------------------------------------------------------------------------ listening

  /** Whether what was typed may go: true at once where nothing was. */
  const untMayLeave = async () => !unt?.touched || await askServerConfirm({ title: "Leave without saving?", body: "Your changes to the set-up are lost.", action: "Leave" });

  async function untBack() {
    const state = unt;
    if (untWork() || !await untMayLeave() || unt !== state) return;
    const from = state.page;
    $("untBody").innerHTML = `<p class="hint">Loading the network…</p>`;
    $("untActions").innerHTML = "";
    await untMain("", from === "import" ? "untImport" : state.definition ? "untChange" : "untSetUp");
  }

  async function untClose() {
    const state = unt;
    if (await untMayLeave() && unt === state) $("untDialog").close();
  }

  // A press holds the redraws back until its click has been heard, wherever it ends.
  document.addEventListener("pointerdown", event => { if (unt && event.target instanceof Element && event.target.closest("#untDialog")) untPressed = true; }, true);
  for (const end of ["pointerup", "pointercancel", "dragend"]) document.addEventListener(end, () => { if (untPressed) setTimeout(() => { untPressed = false; untFlush(); }, 0); }, true);

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("button") : null;
    if (!t) return;
    if (t.dataset.untOpen !== undefined) { untOpen(t); return; }
    if (t.id === "untClose") { untClose(); return; }
    if (!unt || !t.closest("#untDialog") || (t.getAttribute("aria-disabled") === "true" && !untWork())) return;
    if (untWork()) { untSay(`Wait until this is over: ${untWork()}`.trim()); return; }
    if (t.dataset.untUpdate) { untUpdate(t, unt.subs[+t.dataset.untUpdate]); return; }
    if (t.dataset.untAll) { untUpdate(t, null, unt.net.tiers[+t.dataset.untAll]); return; }
    if (t.dataset.untAdd) { untAdd(t.dataset.untAdd, t.dataset.i); return; }
    if (t.dataset.untDrop) { untDropped(t); return; }
    if (t.dataset.untJump) { untJump(t.dataset.untJump); return; }
    ({
      untSetUp, untChange: untSetUp, untRules, untImport, untSave, untTake, untBack, untValidate, untOn, untOff, untRemove, untAgain: () => untMain(),
      untMoreErrors: () => untDo(t, "", async () => { const state = unt, first = unt.shown; unt.shown += UNT_PAGE; await untNumbers(state); if (unt !== state || !$("untErrors")) return; untDrawErrors(); $(`untE${first}`)?.focus(); }),
      untMoreSubs: () => { const there = new Set([...document.querySelectorAll('[id^="untS"][scope]')].map(x => x.id)); unt.subsShown += UNT_PAGE; untDrawSubs();
        ([...document.querySelectorAll('[id^="untS"][scope]')].find(x => !there.has(x.id)) || $("untSubsHead")).focus(); },
      "unt-more-rules": () => { const first = unt.rules.shown; unt.rules.shown += UNT_PAGE * 2; $("unt-rule-list").innerHTML = untDrawRuleList(unt.draft); $(`unt-r${first}`)?.focus(); },
      "unt-rule-keep": untKeepRule, "unt-rule-cancel": () => { unt.rules.add = null; untDrawSetup("unt-rule-add"); },
    })[t.id]?.(t);
  });

  document.addEventListener("change", event => {
    const t = event.target;
    if (!unt || !(t instanceof Element) || !t.closest("#untDialog")) return;
    if (t.type === "file") untFile(t);
    else if (t.dataset.untMap !== undefined) { unt.touched = true; if (t.value) unt.file.map.set(Number(t.dataset.untMap), Number(t.value)); else unt.file.map.delete(Number(t.dataset.untMap)); }
    else if (t.id === "unt-importTolerance") unt.file.tolerance = t.value;
    else if (unt.draft) untChanged(t);
  });

  document.addEventListener("input", event => {
    const t = event.target;
    if (!(t instanceof Element) || !t.closest("#untDialog")) return;
    // What is typed counts before the field is left: Escape asks about it too. A search is no change.
    if (unt?.draft && t.dataset.untFind === undefined && !/^unt-rule-(find|filter)$/.test(t.id) && t.type !== "file") unt.touched = true;
    if (unt?.draft && t.dataset.untFind !== undefined) {
      const i = Number(t.dataset.untFind), s = unt.draft.sources[i];
      unt.finds.set(s.sourceId, t.value);
      $(`unt-kinds-${i}`).innerHTML = untDrawKinds(s, i, unt.draft);
      const n = document.querySelectorAll(`#unt-kinds-${i} > ul > li`).length;
      untSayLater(n ? `Asset types: ${num(n)}` : "No asset type has such a name.");
    } else if (unt?.draft && t.id === "unt-rule-find") {
      unt.rules.find = t.value.trim();
      unt.rules.shown = UNT_FEW;
      $("unt-rule-list").innerHTML = untDrawRuleList(unt.draft);
      untSayLater($("unt-rule-list").querySelector("p.hint").textContent);
    }
    if (!t.getAttribute("aria-invalid")) return;
    t.removeAttribute("aria-invalid");
    const left = (t.getAttribute("aria-describedby") || "").replace(/\s*untSays/, "").trim();
    if (left) t.setAttribute("aria-describedby", left); else t.removeAttribute("aria-describedby");
    untSay("");
  });

  // `toggle` does not bubble: heard on its way down. What is in a closed part is drawn when it is opened.
  document.addEventListener("toggle", event => {
    const t = event.target, key = t instanceof Element ? t.dataset.untDetails : undefined;
    if (!unt?.draft || key === undefined || !t.isConnected) return;
    if (!untOpened(t)) return;
    if (t.open) { untDrawSetup(); $(`unt-sum-${key}`)?.focus({ preventScroll: true }); }
  }, true);

  document.addEventListener("DOMContentLoaded", () => {
    $("untDialog")?.addEventListener("cancel", event => { if (unt?.touched) { event.preventDefault(); untClose(); } });
    $("untDialog")?.addEventListener("close", () => {
      const going = untWork();
      if (going) { if ($("untState")) $("untState").textContent = going; toast(`${unt.title}: ${going} You can go on working; it does not stop.`, "info"); }
      const made = unt?.made;
      unt = untDue = null;
      untPressed = false;
      if (untReturn?.isConnected) untReturn.focus(); else document.querySelector("[data-unt-open]")?.focus();
      untReturn = null;
      // The page behind shows the layers there were: it is read again, and its button takes the focus when it is drawn.
      if (made && typeof serviceLayersMade === "function") { untRefocus = Date.now() + 8000; serviceLayersMade(); }
    });
  });

  root.untDraw = untDraw;
  root.untSaid = UNT_SAID;
})(typeof globalThis !== "undefined" ? globalThis : this);
