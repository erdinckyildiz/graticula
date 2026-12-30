"use strict";
// ADR-370 §5.4: what Map Viewer's Trace tool reads from a network, asks of it and makes of its answer.
const test = require("node:test");
const assert = require("node:assert");
const T = require("../../src/Graticula.Host/wwwroot/trace-core.js");

const element = {
  name: "Water",
  terminalConfigurations: [{ terminalConfigurationId: 2, terminals: [{ terminalId: 5, terminalName: "In", isUpstreamTerminal: true }, { terminalId: 6, terminalName: "Out" }] }],
  networkAttributes: [{ name: "Shape length", usageType: "esriUNAUTShapeLength" }, { name: "Tier rank", usageType: "esriUNAUTTierRank" }, { name: "Open", usageType: "esriUNAUTUnknown" }],
  categories: [{ name: "Isolating" }],
  domainNetworks: [
    { domainNetworkName: "Structure", isStructureNetwork: true, junctionSources: [{ sourceId: 3, layerId: 9, assetGroups: [] }], edgeSources: [] },
    {
      domainNetworkName: "Pipes", domainNetworkAliasName: "Pipe network",
      junctionSources: [{ sourceId: 4, layerId: 0, utilityNetworkFeatureClassUsageType: "esriUNFCUTDevice", assetGroups: [{ assetGroupCode: 1, assetGroupName: "Valve",
        assetTypes: [{ assetTypeCode: 7, assetTypeName: "Gate", terminalConfigurationId: 2 }] }] }],
      edgeSources: [{ sourceId: 5, layerId: 1, utilityNetworkFeatureClassUsageType: "esriUNFCUTLine", assetGroups: [{ assetGroupCode: 1, assetGroupName: "Main", assetTypes: [{ assetTypeCode: 0, assetTypeName: "Unknown" }] }] }],
      tiers: [{ name: "Zone", rank: 2, updateSubnetworkTraceConfiguration: {} },
        { name: "System", rank: 1, validSubnetworkControllers: [{ assetGroupCode: 1, assetTypes: [{ assetTypeCode: 7 }] }],
          updateSubnetworkTraceConfiguration: { functions: [{ functionType: "add" }], conditionBarriers: [{ name: "A", combineUsingOr: false }, { name: "B", combineUsingOr: false }] } }],
    },
  ],
};

test("a network is read from its data element: classes, tiers by rank, and only the attributes a person chooses", () => {
  const net = T.read(element);
  assert.deepStrictEqual(net.tiers.map(t => t.name), ["System", "Zone"]);
  assert.deepStrictEqual(net.attributes, ["Shape length", "Open"]);
  assert.strictEqual(net.sources.get(3).starts, false);
  assert.strictEqual(net.sources.get(5).edge, true);
  assert.deepStrictEqual(T.typeOf(net, 4, 1, 7).terminals.map(t => t.id), [5, 6]);
  assert.ok(net.tiers[0].controllers.has("1/7"));
  assert.deepStrictEqual(T.read(element, true).types, ["connected", "upstream", "downstream", "shortestPath"]);
});

test("a tier brings what stops it, and a condition of the person's stops the trace as well as any of the tier's", () => {
  const how = T.configuration(T.read(element), { type: "downstream", tier: "System", conditions: [{ name: "Open", operator: "equal", value: "0" }, { name: "Open", value: "" }] });
  assert.strictEqual(how.tierName, "System");
  assert.strictEqual(how.domainNetworkName, "Pipes");
  assert.deepStrictEqual(how.functions, []);
  assert.deepStrictEqual(how.conditionBarriers.map(c => [c.name, c.combineUsingOr]), [["A", true], ["Open", false], ["B", true], ["Open", false]]);
});

test("a connected trace asks for no tier, and an isolation trace looks for the category chosen", () => {
  const net = T.read(element);
  assert.strictEqual(T.configuration(net, { type: "connected", tier: "System" }).tierName, undefined);
  assert.strictEqual(T.configuration(net, { type: "isolation", tier: "System", category: "Isolating" }).filterBarriers[0].type, "category");
  assert.strictEqual(T.configuration(net, { type: "shortestPath" }).shortestPathNetworkAttributeName, "Shape length");
});

test("what is missing is said, and a line is started from part of its length", () => {
  const start = { kind: "startingPoint", globalId: "a" };
  assert.ok(T.missing({ type: "connected" }, []));
  assert.ok(T.missing({ type: "shortestPath" }, [start]));
  assert.strictEqual(T.missing({ type: "shortestPath" }, [start, start]), null);
  assert.deepStrictEqual(T.locations([{ ...start, edge: true, along: 0.25 }, { ...start, terminal: 5 }]),
    [{ traceLocationType: "startingPoint", globalId: "a", percentAlong: 0.25 }, { traceLocationType: "startingPoint", globalId: "a", terminalId: 5 }]);
  const at = T.along([[[0, 0], [10, 0], [10, 10]]], 11, 5);
  assert.strictEqual(at.along, 0.75);
  assert.strictEqual(at.away, 1);
});

test("a result counts a feature once, however many of its parts and terminals were reached", () => {
  const net = T.read(element);
  const said = T.counted(net, [
    { networkSourceId: 5, globalId: "{A}", objectId: 1, assetGroupCode: 1, assetTypeCode: 0, positionFrom: 0 },
    { networkSourceId: 5, globalId: "{a}", objectId: 1, assetGroupCode: 1, assetTypeCode: 0, positionFrom: 0.5 },
    { networkSourceId: 4, globalId: "{B}", objectId: 1, assetGroupCode: 1, assetTypeCode: 7 },
    { networkSourceId: 1, globalId: "{C}", objectId: 1 },
  ]);
  assert.strictEqual(said.total, 2);
  assert.deepStrictEqual(said.sources.map(s => s.kinds), [[["Main", 1]], [["Valve: Gate", 1]]]);
});

test("a condition or a total that is not finished is found with the control that lacks something", () => {
  assert.equal(T.unfinished({ conditions: [{ name: "A", value: 0 }], functions: [] }), null);
  assert.equal(T.unfinished({ conditions: [{ name: "A", value: "1" }, { name: "" }], functions: [] }).focus, "wmtr-cn-1");
  assert.equal(T.unfinished({ conditions: [{ name: "A", value: "" }], functions: [] }).focus, "wmtr-cv-0");
  assert.equal(T.unfinished({ conditions: [], functions: [{ name: "" }] }).n, 1);
});
