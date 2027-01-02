"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const Q = require("../../src/Graticula.Host/wwwroot/quality-core.js");

// ADR-403 §5.7: what the pages know of a rule without a server.
const say = (s, ...a) => s.replace(/\{(\d+)\}/g, (m, i) => a[i] ?? m);
const layer = { service: "hosted/parcels", layer: 0 };
const full = { field: "code", fields: ["code", "block"], min: "1", max: "9", pattern: "email", compare: "<=", other: "end", against: { service: "hosted/zones", layer: 2 }, againstField: "id", distance: "3", expression: "A > 1" };

test("every kind says what it lacks, and is one sentence when it lacks nothing", () => {
  for (const k of Q.KINDS) {
    const rule = { id: "r1", name: "N", kind: k.kind, layer, severity: "3" };
    const needs = k.asks.some(a => !a.endsWith("?")) || k.one;
    assert.equal(!!Q.problem(rule), !!needs, k.kind);
    const whole = { ...rule, ...full };
    assert.equal(Q.problem(whole), null, k.kind);
    const kept = Q.written(whole), words = Q.sentence(kept, say, { layer: l => l.service.split("/").pop() });
    assert.ok(words.length > 8 && !/undefined|\{\d\}/.test(words), `${k.kind}: ${words}`);
    assert.deepEqual(Object.keys(kept).filter(a => !["id", "name", "kind", "severity", "layer"].includes(a)).sort(), k.asks.map(a => a.replace("?", "")).filter(a => a in full).sort(), k.kind);
  }
});

test("a limit is a number, and the upper one is not below the lower", () => {
  const size = { kind: "size", layer };
  assert.equal(Q.problem({ ...size, min: "ten" }).at, "min");
  assert.equal(Q.problem({ ...size, min: "10", max: "9" }).at, "max");
  assert.equal(Q.problem({ ...size, min: ".5" }), null);
  assert.equal(Q.problem({ kind: "near", layer, against: layer, distance: "0" }).at, "distance");
});

test("a rule about shapes is not offered for a layer that cannot break it", () => {
  assert.equal(Q.fits("loose", "esriGeometryPolygon"), false);
  assert.equal(Q.fits("loose", "esriGeometryPolyline"), true);
  assert.equal(Q.fits("size", "esriGeometryPoint"), false);
  assert.equal(Q.fits("valid", null), false);
  assert.equal(Q.fits("required", null), true);
});

test("the findings layer has a name a service may have", () => {
  for (const title of ["Parsel ve boru denetimi", "1. Ölçüm — ĞÜŞIÖÇ", "فحص", ""]) assert.match(Q.serviceName(title), /^[a-z][a-z0-9_]*_findings_[a-z0-9]{5}$/);
});

test("how a finding stands", () => {
  assert.equal(Q.stands({ outcome: "accepted", esritask_status: 3 }), "accepted");
  assert.equal(Q.stands({ esritask_status: 3 }), "done");
  assert.equal(Q.stands({ esritask_status: 2, esritask_assignee: "a" }), "working");
  assert.equal(Q.stands({ esritask_status: 1, esritask_assignee: "a" }), "given");
  assert.equal(Q.found("SelfIntersection", s => `<${s}>`), "<The outline crosses itself>");
  assert.equal(Q.found("A2", s => `<${s}>`), "A2");
});
