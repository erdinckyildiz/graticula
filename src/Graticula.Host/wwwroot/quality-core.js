/*
  What Studio's data quality pages know without a page — ADR-403 §5.2: the kinds of rule and what each asks for, what is missing
  from one, a rule in one sentence, and the layer its findings are kept in. No document and no server, so that Node tests it.
*/
(function (root) {
  "use strict";

  /*
    `asks` names the settings in the order they are written; one with `?` may be left out. `shape` says which layers it is for:
    any, line, sized (lines and areas) or none for rules about values.
  */
  const KINDS = [
    { kind: "required", group: "values", name: "Has a value", about: "The field is filled in.", asks: ["field"] },
    { kind: "range", group: "values", name: "Between two limits", about: "The number or date is not smaller or larger than it may be.", asks: ["field", "min?", "max?"], one: ["min", "max"] },
    { kind: "list", group: "values", name: "One of a list", about: "The value is one of those you write, or of the field's own list.", asks: ["field", "values?"] },
    { kind: "pattern", group: "values", name: "Written in a form", about: "The text looks like an e-mail address, a phone number or a pattern of your own.", asks: ["field", "pattern"] },
    { kind: "length", group: "values", name: "So many characters", about: "The text is not shorter or longer than it may be.", asks: ["field", "min?", "max?"], one: ["min", "max"] },
    { kind: "unique", group: "values", name: "No two alike", about: "No two features have the same value in a field, or in several together.", asks: ["fields"] },
    { kind: "compare", group: "values", name: "Two fields fit together", about: "For example, a repair is not earlier than the construction.", asks: ["field", "compare", "other"] },
    { kind: "related", group: "values", name: "Found in another layer", about: "The value is also in a field of another layer or table.", asks: ["field", "against", "againstField", "againstWhere?"] },
    { kind: "expression", group: "values", name: "A condition of your own", about: "Every feature that fits the condition is wrong.", asks: ["expression"] },
    { kind: "empty", group: "shapes", name: "Has a shape", about: "The feature is somewhere: its shape is not missing.", asks: [], shape: "any" },
    { kind: "valid", group: "shapes", name: "The shape is sound", about: "No area crosses its own edge and nothing is broken in the shape.", asks: [], shape: "any" },
    { kind: "size", group: "shapes", name: "Area or length", about: "No area is smaller or larger, and no line shorter or longer, than it may be.", asks: ["min?", "max?"], one: ["min", "max"], shape: "sized" },
    { kind: "duplicate", group: "shapes", name: "No two in one place", about: "No two features have exactly the same shape.", asks: [], shape: "any" },
    { kind: "overlap", group: "shapes", name: "No overlaps", about: "No two areas lie on one another, and no two lines run along one another.", asks: ["distance?"], shape: "sized" },
    { kind: "loose", group: "shapes", name: "Lines meet at their ends", about: "Every end of a line touches another line.", asks: ["distance?"], shape: "line" },
    { kind: "within", group: "others", name: "Inside another layer", about: "Every feature lies inside the features of another layer.", asks: ["against", "againstWhere?", "distance?"], shape: "any" },
    { kind: "near", group: "others", name: "Near another layer", about: "Every feature has one of another layer near it.", asks: ["against", "againstWhere?", "distance"], shape: "any" },
    { kind: "apart", group: "others", name: "Away from another layer", about: "No feature touches, or comes too near to, one of another layer.", asks: ["against", "againstWhere?", "distance?"], shape: "any" },
  ];
  const GROUPS = { values: "What is written", shapes: "Where it is", others: "Against another layer" };
  const PATTERNS = { email: "An e-mail address", phone: "A phone number", url: "A web address", digits: "Digits only" };
  const COMPARISONS = { "=": "is the same as", "!=": "is not the same as", "<": "is less than", "<=": "is not more than", ">": "is more than", ">=": "is not less than" };
  const SEVERITY = { 1: "Low", 2: "Medium", 3: "High", 4: "Critical" };
  const of = kind => KINDS.find(k => k.kind === kind) || null;
  const list = v => (Array.isArray(v) ? v : []);
  const copy = v => JSON.parse(JSON.stringify(v));

  /** Whether a kind of rule can be asked of a layer with this shape, an ArcGIS geometry type or nothing for a table. */
  function fits(kind, geometryType) {
    const shape = (of(kind) || {}).shape;
    if (!shape) return true;
    if (!geometryType) return false;
    const line = /Polyline$/.test(geometryType), area = /Polygon$/.test(geometryType);
    return shape === "any" || (shape === "line" ? line : line || area);
  }

  const empty = v => v === undefined || v === null || v === "" || (Array.isArray(v) && !v.length);
  const numeral = v => /^[-+]?(\d+\.?\d*|\.\d+)$/.test(String(v));

  /** What keeps a rule from being saved: `{ at, why }`, or null. */
  function problem(rule) {
    const k = of(rule.kind);
    if (!rule.layer || !rule.layer.service) return { at: "layer", why: "Choose the layer the rule is about." };
    if (!k) return { at: "kind", why: "Choose what has to be true." };
    const WHY = { field: "Choose a field.", fields: "Choose at least one field.", pattern: "Choose a form, or write a pattern.", compare: "Choose how they are compared.", other: "Choose the other field.",
      against: "Choose the other layer.", againstField: "Choose the field it is looked for in.", expression: "Write the condition.", distance: "Write how near, in metres." };
    for (const ask of k.asks.filter(a => !a.endsWith("?"))) if (empty(rule[ask])) return { at: ask, why: WHY[ask] };
    if (k.one && k.one.every(a => empty(rule[a]))) return { at: k.one[0], why: "Write at least one of the two limits." };
    if (["size", "length"].includes(rule.kind)) for (const a of k.one) if (!empty(rule[a]) && !numeral(rule[a])) return { at: a, why: "This is a number." };
    if (!empty(rule.distance) && (!numeral(rule.distance) || Number(rule.distance) < 0)) return { at: "distance", why: "This is a number that is not negative." };
    if (rule.kind === "near" && !(Number(rule.distance) > 0)) return { at: "distance", why: "Write how near, in metres." };
    if (k.one && k.one.every(a => !empty(rule[a]) && numeral(rule[a])) && Number(rule.min) > Number(rule.max)) return { at: "max", why: "The upper limit is below the lower one." };
    return null;
  }

  /** A rule as it is kept: only what its kind asks for. */
  function written(rule) {
    const k = of(rule.kind), out = { id: rule.id, name: String(rule.name || "").trim(), kind: rule.kind, severity: Number(rule.severity) || 2, layer: { service: rule.layer.service, layer: Number(rule.layer.layer) || 0 } };
    for (const a of ["help", "where"]) if (!empty(rule[a]) && String(rule[a]).trim()) out[a] = String(rule[a]).trim();
    for (const ask of k ? k.asks : []) {
      const name = ask.replace("?", ""), v = rule[name];
      if (empty(v)) continue;
      out[name] = name === "distance" ? Number(v) : name === "against" ? { service: v.service, layer: Number(v.layer) || 0 } : Array.isArray(v) ? v.map(x => String(x).trim()).filter(Boolean) : String(v).trim();
    }
    return out;
  }

  /** An id no rule has or had: the findings of one that was removed are not taken for another's. */
  const idOf = (random = Math.random) => "r" + Array.from({ length: 8 }, () => "abcdefghjkmnpqrstuvwxyz23456789"[Math.floor(random() * 31)]).join("");

  /** What a rule says, in one sentence. `say` translates; `named` gives a field's or a layer's own name. */
  function sentence(rule, say, named = {}) {
    const field = named.field || (f => f), layer = named.layer || (l => l.service), f = rule.field ? field(rule.field) : "", d = empty(rule.distance) ? 0 : Number(rule.distance);
    const limits = (both, least, most) => (!empty(rule.min) && !empty(rule.max) ? say(both, rule.min, rule.max, f) : !empty(rule.min) ? say(least, rule.min, f) : say(most, rule.max, f));
    switch (rule.kind) {
      case "required": return say("{0} has a value", f);
      case "range": return limits("{2} is from {0} to {1}", "{1} is not less than {0}", "{1} is not more than {0}");
      case "list": return list(rule.values).length ? say("{0} is one of: {1}", f, list(rule.values).slice(0, 5).join(", ") + (rule.values.length > 5 ? "…" : "")) : say("{0} is one of its own list", f);
      case "pattern": return PATTERNS[rule.pattern] ? say({ email: "{0} is an e-mail address", phone: "{0} is a phone number", url: "{0} is a web address", digits: "{0} has digits only" }[rule.pattern], f) : say("{0} looks like {1}", f, rule.pattern);
      case "length": return limits("{2} has from {0} to {1} characters", "{1} has {0} characters or more", "{1} has {0} characters or fewer");
      case "unique": return say("No two features have the same {0}", list(rule.fields).map(field).join(" + "));
      case "compare": return say({ "=": "{0} is the same as {1}", "!=": "{0} is not the same as {1}", "<": "{0} is less than {1}", "<=": "{0} is not more than {1}", ">": "{0} is more than {1}", ">=": "{0} is not less than {1}" }[rule.compare] || "{0} fits {1}", f, field(rule.other || ""));
      case "related": return say("{0} is found in {1}", f, layer(rule.against));
      case "expression": return say("Nothing fits: {0}", rule.expression);
      case "empty": return say("Every feature has a shape");
      case "valid": return say("Every shape is sound");
      case "size": return limits("The area or length is from {0} to {1}", "The area or length is not less than {0}", "The area or length is not more than {0}");
      case "duplicate": return say("No two features are in exactly one place");
      case "overlap": return d ? say("No two features overlap by more than {0}", d) : say("No two features overlap");
      case "loose": return d ? say("Every end of a line is within {0} metres of another line", d) : say("Every end of a line touches another line");
      case "within": return say("Every feature is inside {0}", layer(rule.against));
      case "near": return say("Every feature is within {0} metres of {1}", d, layer(rule.against));
      case "apart": return d ? say("No feature is within {0} metres of {1}", d, layer(rule.against)) : say("No feature touches {0}", layer(rule.against));
      default: return rule.kind || "";
    }
  }

  /** The columns of the layer findings are kept in, beside a task's own, which the map's tasks add — QualityFindings.Own. */
  const COLUMNS = [["finding_key", "Text", "Key"], ["rule_id", "Text", "Rule id"], ["rule_name", "Text", "Rule"], ["source_layer", "Text", "Layer"], ["feature_id", "Text", "Feature"], ["other_id", "Text", "Other feature"],
    ["found_value", "Text", "What was found"], ["outcome", "Text", "Outcome"], ["found_at", "Date", "Found"], ["closed_at", "Date", "Closed"], ["reopened", "Integer", "Times it came back"]];

  /** A service name for the findings of a check: letters of its title, and some that nothing else has. */
  function serviceName(title, random = Math.random) {
    const base = String(title || "").normalize("NFKD").replace(/[\u0300-\u036f]/g, "").replace(/ı/g, "i").replace(/[^A-Za-z0-9]+/g, "_").replace(/^[^A-Za-z]+|_+$/g, "").toLowerCase().slice(0, 30).replace(/_+$/, "");
    return `${base || "quality"}_findings_${idOf(random).slice(1, 6)}`;
  }

  /** What a shape's fault is called by the geometry engine, in words. */
  const FAULTS = { SelfIntersection: "The outline crosses itself", RingSelfIntersection: "The outline touches itself", CrossesItself: "The line crosses itself", HoleOutsideShell: "A hole lies outside the area", NestedHoles: "A hole lies inside another hole", NestedShells: "A part lies inside another part",
    DisconnectedInteriors: "A hole cuts the area in two", DuplicateRings: "An outline is there twice", TooFewPoints: "There are too few points", InvalidCoordinate: "A coordinate is not a number", RingNotClosed: "The outline is not closed" };
  /** What was found, for whoever reads it. */
  const found = (value, say) => (FAULTS[value] ? say(FAULTS[value]) : value);

  /** What is wrong with the feature of a finding, as its rule's name says what ought to be. `rule` is null when it was removed since. */
  function broken(rule, { value, other }, say, named = {}) {
    const field = named.field || (f => f), layer = named.layer || (l => l.service), v = value ? found(value, say) : "", f = rule && rule.field ? field(rule.field) : "";
    switch (rule && rule.kind) {
      case "required": return say("{0} is empty", f);
      case "unique": return say("The same as another: {0}", v);
      case "compare": return say("{0} and {1} do not fit: {2}", f, field(rule.other || ""), v);
      case "related": return say("{0} is not in {1}: {2}", f, layer(rule.against), v);
      case "range": case "list": case "pattern": case "length": return say("{0} is: {1}", f, v);
      case "expression": return say("It fits the condition: {0}", rule.expression);
      case "empty": return say("It has no shape");
      case "size": return say("Its area or length is {0}", v);
      case "duplicate": return say("In the same place as feature {0}", other);
      case "overlap": return say("Overlaps feature {0}", other);
      case "loose": return say("An end touches no other line");
      case "within": return say("Not inside {0}", layer(rule.against));
      case "near": return say("Nothing of {0} is near enough", layer(rule.against));
      case "apart": return say("Too near to feature {0} of {1}", other, layer(rule.against));
      default: return v;
    }
  }
  /** Whether a finding of a kind is about two features of one layer. */
  const pairs = kind => kind === "duplicate" || kind === "overlap";

  /** How a finding stands: open, done, accepted, fixed or withdrawn. */
  const stands = a => (a.outcome === "accepted" ? "accepted" : a.outcome === "withdrawn" ? "withdrawn" : a.outcome === "fixed" ? "fixed" : a.esritask_status === 3 ? "done" : a.esritask_status === 2 ? "working" : a.esritask_assignee ? "given" : "open");

  const api = { KINDS, GROUPS, PATTERNS, COMPARISONS, SEVERITY, COLUMNS, of, list, copy, fits, problem, written, idOf, sentence, found, broken, pairs, serviceName, stands, numeral };
  if (typeof module !== "undefined" && module.exports) module.exports = api; else root.GraticulaQuality = api;
})(typeof window === "undefined" ? globalThis : window);
