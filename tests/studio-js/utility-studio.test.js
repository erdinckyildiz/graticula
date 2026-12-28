// The Network dialog's pure half — ADR-370 §5.10.
const test = require("node:test");
const assert = require("node:assert/strict");
const U = require("../../src/Graticula.Host/wwwroot/utility-studio.js");

const point = { id: 0, geometryType: "esriGeometryPoint" }, line = { id: 1, geometryType: "esriGeometryPolyline" };
const area = { id: 2, geometryType: "esriGeometryPolygon" }, table = { id: 3, table: true };
const F = (...names) => names.map(n => ({ name: n, type: "esriFieldTypeInteger" }));

test("a layer is offered the roles its shape can have, and a trace network has fewer", () => {
  assert.deepEqual(U.untRoles(point, false), ["device", "junction", "assembly", "structureJunction"]);
  assert.deepEqual(U.untRoles(line, true), ["line"]);
  assert.deepEqual(U.untRoles(area, true), []);
  assert.deepEqual(U.untRoles(table, false), ["junctionObject", "edgeObject", "structureJunctionObject", "structureEdgeObject"]);
  assert.deepEqual(U.untRoles({ geometryType: "esriGeometryMultipoint" }, false), []);
});

test("a role numbers the class from 3, takes the usual fields and brings the structure network when it is one", () => {
  const d = U.untNew("N", false);
  const s = U.untPut(d, 1, "line", F("AssetGroup", "assettype", "fromdeviceterminal"));
  assert.equal(s.sourceId, 3);
  assert.equal(s.groupField, "AssetGroup");
  assert.equal(s.fromTerminalField, "fromdeviceterminal");
  assert.equal(s.toTerminalField, undefined);
  assert.equal(s.subnetworkField, "subnetworkname");
  const pole = U.untPut(d, 0, "structureJunction", []);
  assert.equal(d.domainNetworks.length, 2);
  assert.equal(pole.domainNetworkId, d.domainNetworks.find(x => x.structure).id);
  assert.equal(pole.subnetworkField, undefined);
  U.untPut(d, 0, "", []);
  assert.equal(d.domainNetworks.length, 1);
  assert.equal(d.sources.length, 1);
});

test("taking a layer out takes its attributes' fields and its rules with it", () => {
  const d = U.untNew("N", false);
  U.untPut(d, 1, "line", []); U.untPut(d, 0, "device", []);
  d.attributes.push({ id: 1, name: "A", fields: [{ sourceId: 3, field: "x" }, { sourceId: 4, field: "y" }] });
  d.rules.push({ kind: "junctionEdge", from: { sourceId: 3, group: 0, type: 0 }, to: { sourceId: 4, group: 0, type: 0 } });
  U.untPut(d, 0, "", []);
  assert.deepEqual(d.attributes[0].fields, [{ sourceId: 3, field: "x" }]);
  assert.equal(d.rules.length, 0);
});

test("the kinds are those of the rows and of the value lists, and keep what was set on them", () => {
  const s = { groupField: "g", typeField: "t", groups: [{ code: 1, name: "Old", types: [{ code: 5, name: "x", categories: ["C"], role: "container" }] }] };
  const kinds = U.untKinds(s, [{ group: 1, type: 5 }, { group: 2, type: null }], { group: { 1: "Switch", 3: "Fuse" }, type: { "*": { 5: "Open" } } });
  assert.deepEqual(kinds.map(k => [k.code, k.name, k.types.map(t => t.code)]), [[1, "Switch", [5]], [2, "", [0]], [3, "Fuse", [5]]]);
  assert.deepEqual(kinds[0].types[0].categories, ["C"]);
  assert.equal(kinds[0].types[0].name, "Open");
  assert.equal(U.untKindName({ ...s, groups: kinds }, 1, 5), "Switch: Open");
  const plain = U.untKinds({ groups: [] }, [], { group: {}, type: {} });
  assert.deepEqual(plain.map(k => k.types.map(t => t.code)), [[0]]);
});

test("what is sent leaves out what names something that is gone, and keeps what is not finished for the check to find", () => {
  const d = U.untNew("N", false);
  U.untPut(d, 1, "line", []); U.untPut(d, 0, "device", []);
  d.sources[1].groups[0].types[0].terminalConfigurationId = 9;
  d.attributes.push({ id: 1, name: "Empty", fields: [] }, { id: 2, name: "Len", usage: "shapeLength", fields: [] }, { id: 3, name: "S", fields: [{ sourceId: 4, field: "status" }] });
  d.rules.push({ kind: "junctionEdge", from: { sourceId: 3, group: 0, type: 7 }, to: { sourceId: 4, group: 0, type: 0 } });
  d.tiers.push({ id: 1, name: "T", subnetworkDefinition: { traceConfiguration: { conditionBarriers: [{ name: "", value: 1 }, { name: "S", value: 0 }], functions: [{ functionType: "add", networkAttributeName: "" }] } } });
  const it = U.untSend(d, new Map([[0, F("status")], [1, []]]));
  assert.deepEqual(it.attributes.map(a => a.name), ["Empty", "Len", "S"]);
  assert.equal(it.attributes[2].whole, true);
  assert.equal(it.sources[1].groups[0].types[0].terminalConfigurationId, 0);
  assert.equal(it.rules.length, 0);
  assert.equal(it.tiers[0].subnetworkDefinition.traceConfiguration.conditionBarriers.length, 2);
  assert.equal(d.attributes.length, 3);
});

test("what is wrong is said with the place it is at", () => {
  const d = U.untNew("N", false);
  assert.equal(U.untWrong(d).at, "roles");
  U.untPut(d, 1, "line", []);
  assert.equal(U.untWrong(d), null);
  d.tiers.push({ id: 1, name: "A" }, { id: 2, name: "a " });
  assert.equal(U.untWrong(d).at, "tiers.1.name");
  d.tiers = []; d.terminalConfigurations.push({ id: 1, name: "T", terminals: [{ id: 2, name: "" }] });
  assert.equal(U.untWrong(d).at, "terminalConfigurations.0.terminals.0.name");
  assert.equal(U.untWrong({ ...d, tolerance: 0 }).at, "tolerance");
});

/** A network with one attribute that a tier's condition, a second attribute's comparison and a total read. */
const withTier = () => { const d = withSets(); d.name = "N"; d.tolerance = 1;
  d.attributes = [{ id: 1, name: "Status", usage: "none", fields: [{ sourceId: 4, field: "s" }] }, { id: 2, name: "Load", usage: "none", fields: [{ sourceId: 4, field: "l" }] }];
  d.tiers = [{ id: 1, name: "MV", subnetworkDefinition: { traceConfiguration: {
    conditionBarriers: [{ name: "Status", type: "networkAttribute", operator: "equal", value: 1, isSpecificValue: true }, { name: "Load", type: "networkAttribute", operator: "equal", value: "status", isSpecificValue: false }, { name: "Category", type: "category", operator: "equal", value: "Status" }],
    functions: [{ functionType: "add", networkAttributeName: "Load", conditions: [{ name: "Status", type: "networkAttribute", operator: "equal", value: 0 }] }],
    propagators: [{ networkAttributeName: "Status" }] } } }];
  return d; };
const howOf = d => d.tiers[0].subnetworkDefinition.traceConfiguration;

test("a layer that leaves and comes back in the same role has everything it had", () => {
  const d = withTier(), before = JSON.stringify([d.sources, d.attributes, d.rules]);
  U.untPut(d, 0, "", []);
  assert.equal(d.rules.length, 0);
  assert.deepEqual(U.untGone(d), [{ layerId: 0, rules: 4 }]);
  U.untPut(d, 1, "", []);
  U.untPut(d, 1, "line", []);
  U.untPut(d, 0, "device", []);
  assert.deepEqual(U.untGone(d), []);
  const after = JSON.parse(JSON.stringify([d.sources, d.attributes, d.rules]));
  assert.deepEqual(after[0].map(s => s.sourceId), [3, 4]);
  assert.deepEqual(after[1], JSON.parse(before)[1]);
  assert.equal(after[2].length, 4);
  assert.deepEqual(after[0][1].groups, JSON.parse(before)[0][1].groups);
});

test("the rules of two layers that left come back in either order", () => {
  for (const order of [[1, 0], [0, 1]]) {
    const d = withTier();
    U.untPut(d, 0, "", []); U.untPut(d, 1, "", []);
    for (const id of order) U.untPut(d, id, id ? "line" : "device", []);
    assert.equal(d.rules.length, 4);
  }
});

test("a new layer does not take the number of one that left", () => {
  const d = withTier();
  U.untPut(d, 0, "", []);
  assert.equal(U.untPut(d, 7, "junction", []).sourceId, 5);
});

test("a role chosen again has the fields that were chosen for it", () => {
  const d = withTier();
  d.sources[1].pathField = "mine";
  U.untPut(d, 0, "junction", []);
  assert.equal(d.sources[1].pathField, undefined);
  U.untPut(d, 0, "device", []);
  assert.equal(d.sources[1].pathField, "mine");
});

test("an attribute's new name is its name in every tier, also when it was emptied first", () => {
  const d = withTier();
  U.untRename(d, 0, "");
  U.untRename(d, 0, "Switch");
  const how = howOf(d);
  assert.equal(how.conditionBarriers[0].name, "Switch");
  assert.equal(how.conditionBarriers[1].value, "Switch");
  assert.equal(how.conditionBarriers[2].value, "Status");
  assert.equal(how.functions[0].conditions[0].name, "Switch");
  assert.equal(how.propagators[0].networkAttributeName, "Switch");
  assert.equal(U.untWrong(d), null);
});

test("an attribute that is taken away takes what reads it, and a dry run only counts the tiers", () => {
  const d = withTier();
  assert.equal(U.untTakeAttribute(d, 0, true), 1);
  assert.equal(d.attributes.length, 2);
  U.untTakeAttribute(d, 0);
  assert.deepEqual(howOf(d).conditionBarriers.map(c => c.type), ["category"]);
  assert.equal(howOf(d).propagators.length, 0);
  assert.equal(howOf(d).functions.length, 1);
  assert.equal(U.untWrong(d), null);
});

test("a condition, a total and an attribute that are not finished are refused where they are", () => {
  const p = "tiers.0.subnetworkDefinition.traceConfiguration";
  for (const [change, at] of [[d => { howOf(d).conditionBarriers[0].value = ""; }, `${p}.conditionBarriers.0.value`], [d => { howOf(d).conditionBarriers[0].name = ""; }, "tiers.0.what.0"],
    [d => { howOf(d).conditionBarriers[0].name = "Gone"; }, "tiers.0.what.0"], [d => { howOf(d).functions[0].networkAttributeName = ""; }, `${p}.functions.0.networkAttributeName`],
    [d => { d.attributes.push({ id: 3, name: "New", fields: [] }); }, "attribute-3-3"]]) {
    const d = withTier();
    change(d);
    assert.equal(U.untWrong(d).at, at);
  }
  const d = withTier();
  d.attributes.push({ id: 3, name: "Imported", fields: [] });
  assert.equal(U.untWrong(d, { attributes: [{ id: 3, name: "Imported", fields: [] }] }), null);
});

test("a small distance is written out", () => {
  assert.equal(U.untPlain(1e-8), "0.00000001");
  assert.equal(U.untPlain(0.001), "0.001");
  assert.equal(U.untPlain(""), "");
});

test("a file is read whole, by its entry, or by the element, and a rules file by its rows", () => {
  const element = { domainNetworks: [{ domainNetworkName: "E", junctionSources: [{ layerId: 0, sourceId: 6, utilityNetworkFeatureClassUsageType: "esriUNFCUTDevice", assetGroups: [{ assetGroupName: "Fuse" }] }],
    edgeSources: [{ layerId: 9, sourceId: 7, utilityNetworkFeatureClassUsageType: "esriUNFCUTLine" }] }] };
  for (const f of [element, { dataElement: element }, { layerDataElements: [{ dataElement: {} }, { dataElement: element }] }]) assert.equal(U.untElement(f), element);
  assert.equal(U.untElement({ a: 1 }), null);
  const s = U.untSources(element);
  assert.deepEqual(s.map(x => [x.layerId, x.usage]), [[0, "device"], [9, "line"]]);
  assert.deepEqual([...U.untGuess(s, [point, line, area])], [[0, 0], [9, 1]]);
  assert.equal(U.untRuleRows({ features: [{ attributes: { RULETYPE: 1 } }] }).length, 1);
  assert.equal(U.untRuleRows({ features: [{ attributes: { x: 1 } }] }), null);
});

test("subnetworks are one for each name in a tier, with the controllers that are not deleted", () => {
  const r = (n, c, more) => ({ subnetworkname: n, subnetworkcontrollername: c, tiername: "MV", domainnetworkname: "E", isdirty: 0, isdeleted: 0, ...more });
  const all = U.untSubnetworks([r("R10", "a"), r("R2", "b", { isdirty: 1 }), r("R2", "c", { isdeleted: 1, lastupdatesubnetwork: 5 })]);
  assert.deepEqual(all.map(x => [x.name, x.controllers, x.dirty, x.updated]), [["R2", ["b"], 1, 5], ["R10", ["a"], 0, null]]);
});

const withSets = () => ({ trace: false, domainNetworks: [{ id: 1, name: "N" }], attributes: [], tiers: [],
  terminalConfigurations: [{ id: 2, name: "Two", terminals: [{ id: 2, name: "In" }, { id: 3, name: "Out" }], paths: [] }],
  sources: [{ sourceId: 3, layerId: 1, usage: "line", groups: [{ code: 0, types: [{ code: 0 }] }] },
    { sourceId: 4, layerId: 0, usage: "device", typeField: "k", groups: [{ code: 0, types: [{ code: 1, terminalConfigurationId: 2 }, { code: 2 }] }] }],
  rules: [["junctionEdge", 1, 2], ["junctionEdge", 1, 0], ["junctionEdge", 2, 1], ["containment", 1, 1]].map(([kind, type, terminal]) => ({ kind,
    from: { sourceId: 3, group: 0, type: 0, terminal: 1 }, to: { sourceId: 4, group: 0, type, terminal } })) });

test("taking a terminal configuration away takes the rules that name its terminals, and a dry run only counts them", () => {
  const d = withSets(), before = JSON.stringify(d);
  assert.deepEqual(U.untTakeSet(d, 0, true), { kinds: 1, rules: 1 });
  assert.equal(JSON.stringify(d), before);
  assert.deepEqual(U.untTakeSet(d, 0), { kinds: 1, rules: 1 });
  assert.equal(d.rules.length, 3);
  assert.equal(d.sources[1].groups[0].types[0].terminalConfigurationId, 0);
});

test("a rule from when a kind had one terminal is about every terminal of the configuration it gets", () => {
  const d = withSets();
  d.sources[1].groups[0].types[1].terminalConfigurationId = 2;
  assert.equal(U.untFitRules(d), 0);
  assert.equal(d.rules[2].to.terminal, 0);
  assert.equal(d.rules[0].to.terminal, 2);
});

test("what validating came to is said of the errors there are", () => {
  assert.match(U.untValidated(0, 0), /no errors/);
  assert.match(U.untValidated(1, 0), /1 error is left/);
  assert.match(U.untValidated(2, 3), /2 errors are left/);
  assert.match(U.untValidated(0, 3), /edits made meanwhile/);
});

test("a name is found by any of its words, and an attribute's values by the names its fields give them", () => {
  assert.ok(U.untMatches("Fuse: Cabinet Fuse", "cab fus"));
  assert.ok(!U.untMatches("Fuse: Cabinet Fuse", "switch"));
  const d = { attributes: [{ name: "Status", fields: [{ sourceId: 4, field: "ST" }] }], sources: [{ sourceId: 4, layerId: 0 }] };
  const fields = new Map([[0, [{ name: "st", domain: { codedValues: [{ code: 0, name: "Closed" }, { code: 1, name: "Open" }] } }]]]);
  assert.deepEqual([...U.untValueNames(d, "status", fields)], [[0, "Closed"], [1, "Open"]]);
});

test("a layer the server made for a network of the service is known by its name, and no other is", () => {
  for (const n of ["power_Dirty_Areas", "power_Associations", "Power_Rules", "power_Subnet_Lines", "power_Subnet_Lines_2"]) assert.ok(U.untOwn("power", n), n);
  for (const n of ["Rules", "power_lines", "power_Rules_old", "water_Rules"]) assert.ok(!U.untOwn("power", n), n);
});

test("a name another attribute has takes nothing from that one, and is corrected without a trace", () => {
  const d = withTier(), [a, b] = d.attributes.map(x => x.name), before = JSON.stringify(d.tiers);
  for (const typed of [b, ""]) U.untRename(d, 0, typed);
  U.untRename(d, 0, b);
  assert.equal(JSON.stringify(d.tiers), before);
  assert.notEqual(U.untWrong(d), null);
  U.untRename(d, 0, a);
  assert.equal(JSON.stringify(d.tiers), before);
  assert.equal(U.untWrong(d), null);
});

test("two attributes that change places take their conditions along", () => {
  const d = withTier(), [a, b] = d.attributes.map(x => x.name);
  U.untRename(d, 0, b);
  U.untRename(d, 1, a);
  assert.deepEqual(howOf(d).conditionBarriers.slice(0, 2).map(c => [c.name, c.value]), [[b, 1], [a, b]]);
  assert.equal(howOf(d).propagators[0].networkAttributeName, b);
  assert.equal(howOf(d).functions[0].networkAttributeName, a);
  assert.equal(U.untWrong(d), null);
});

test("taking away an attribute that has another's name leaves the other's conditions", () => {
  const d = withTier(), b = d.attributes[1].name;
  U.untRename(d, 0, b);
  U.untTakeAttribute(d, 0);
  assert.deepEqual(howOf(d).functions.map(f => f.networkAttributeName), [b]);
  assert.equal(d.attributes.length, 1);
});

test("a layer comes back without the rules for terminals that were removed meanwhile", () => {
  const d = withTier();
  d.terminalConfigurations = [{ id: 2, name: "Two", terminals: [{ id: 1, name: "A" }, { id: 2, name: "B" }], paths: [] }];
  const device = d.sources.find(s => s.layerId === 0);
  for (const g of device.groups) for (const t of g.types) t.terminalConfigurationId = 2;
  for (const r of d.rules) for (const s of [r.from, r.to, r.via]) if (s?.sourceId === device.sourceId) s.terminal = 2;
  const rules = d.rules.length;
  U.untPut(d, 0, "", []);
  assert.deepEqual(U.untTakeSet(d, 0), { kinds: 0, rules: 0 });
  const back = U.untPut(d, 0, "device", []);
  assert.ok(back.groups.every(g => g.types.every(t => !t.terminalConfigurationId)));
  assert.ok(U.untLost(d, 0) > 0);
  assert.equal(d.rules.length + U.untLost(d, 0), rules);
});

test("the structure network that left with its last layer comes back as it was", () => {
  const d = U.untNew("N", false);
  U.untPut(d, 0, "structureJunction", []);
  const domain = d.domainNetworks.find(x => x.structure);
  Object.assign(domain, { alias: "Poles" });
  const was = { ...domain };
  U.untPut(d, 0, "", []);
  assert.equal(d.domainNetworks.some(x => x.structure), false);
  U.untPut(d, 0, "structureJunction", []);
  assert.deepEqual(d.domainNetworks.find(x => x.structure), was);
});
