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

test("what is sent leaves out what is empty and what names something that is gone", () => {
  const d = U.untNew("N", false);
  U.untPut(d, 1, "line", []); U.untPut(d, 0, "device", []);
  d.sources[1].groups[0].types[0].terminalConfigurationId = 9;
  d.attributes.push({ id: 1, name: "Empty", fields: [] }, { id: 2, name: "Len", usage: "shapeLength", fields: [] }, { id: 3, name: "S", fields: [{ sourceId: 4, field: "status" }] });
  d.rules.push({ kind: "junctionEdge", from: { sourceId: 3, group: 0, type: 7 }, to: { sourceId: 4, group: 0, type: 0 } });
  d.tiers.push({ id: 1, name: "T", subnetworkDefinition: { traceConfiguration: { conditionBarriers: [{ name: "", value: 1 }, { name: "S", value: 0 }], functions: [{ functionType: "add", networkAttributeName: "" }] } } });
  const it = U.untSend(d, new Map([[0, F("status")], [1, []]]));
  assert.deepEqual(it.attributes.map(a => a.name), ["Len", "S"]);
  assert.equal(it.attributes[1].whole, true);
  assert.equal(it.sources[1].groups[0].types[0].terminalConfigurationId, 0);
  assert.equal(it.rules.length, 0);
  assert.equal(it.tiers[0].subnetworkDefinition.traceConfiguration.conditionBarriers.length, 1);
  assert.equal(it.tiers[0].subnetworkDefinition.traceConfiguration.functions.length, 0);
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
