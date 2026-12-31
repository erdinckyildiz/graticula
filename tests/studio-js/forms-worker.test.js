// The form page's service worker keeps what the page needs with no signal: ADR-362 condition 2 and D-651.
const { test } = require("node:test");
const assert = require("node:assert");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const SOURCE = fs.readFileSync(path.join(__dirname, "../../src/Graticula.Host/wwwroot/forms/sw.js"), "utf8");
const ORIGIN = "https://maps.example";

/** The worker in a small world: a cache, a network that can be cut, and the events it is sent. */
function worker() {
  const kept = new Map(), on = {}, world = { online: true, asked: [] };
  const pathOf = x => new URL(typeof x === "string" ? x : x.url, `${ORIGIN}/forms/`).pathname;
  const answer = p => ({ ok: true, path: p, clone() { return this; } });
  const cache = {
    addAll: async list => { for (const x of list) kept.set(pathOf(x), answer(pathOf(x))); },
    add: async x => { if (!world.online) throw new Error("offline"); kept.set(pathOf(x), answer(pathOf(x))); },
    put: async (x, r) => { kept.set(pathOf(x), r); },
    match: async x => kept.get(pathOf(x)),
  };
  const self = {
    location: { origin: ORIGIN, href: `${ORIGIN}/forms/sw.js`, toString: () => `${ORIGIN}/forms/sw.js` },
    registration: { scope: `${ORIGIN}/forms/` }, clients: { claim: async () => {} }, skipWaiting: async () => {},
    addEventListener: (name, f) => { on[name] = f; },
  };
  const fetch = async x => { world.asked.push(pathOf(x)); if (!world.online) throw new TypeError("offline"); return answer(pathOf(x)); };
  vm.runInNewContext(SOURCE, { self, caches: { open: async () => cache, keys: async () => [], delete: async () => true }, fetch, URL, Response, Promise, String, Array, JSON });
  const send = async (name, event) => {
    let result; const waits = [];
    on[name]({ ...event, waitUntil: p => waits.push(p), respondWith: p => { result = p; } });
    const got = result ? await result : undefined;
    await Promise.all(waits);
    return got;
  };
  return { world, kept, send, get: (p, mode = "no-cors") => send("fetch", { request: { method: "GET", url: ORIGIN + p, mode } }) };
}

test("the reader's words, the organization's language and the typeface are answered with no signal once loaded", async () => {
  const w = worker();
  await w.send("install", {});
  const used = ["/studio/i18n.js", "/studio/locales/tr.js", "/studio/org-locale.js", "/studio/fonts/plex.css", "/studio/fonts/plex/a.woff2"];
  for (const p of used) assert.ok(await w.get(p), p);
  w.world.online = false;
  for (const p of used) assert.strictEqual((await w.get(p)).path, p);
});

test("what the page loaded before there was a worker is kept when the page names it, and nothing else is", async () => {
  const w = worker();
  await w.send("message", { data: { keep: [`${ORIGIN}/studio/locales/ar.js`, `${ORIGIN}/studio/console.js`, "https://elsewhere.example/studio/fonts/x.woff2"] } });
  assert.deepStrictEqual([...w.kept.keys()], ["/studio/locales/ar.js"]);
});

test("the organization's language is asked of the server first, and the rest of Studio is not the worker's", async () => {
  const w = worker();
  await w.get("/studio/org-locale.js");
  await w.get("/studio/org-locale.js");
  assert.strictEqual(w.world.asked.filter(p => p === "/studio/org-locale.js").length, 2);
  assert.strictEqual(await w.get("/studio/console.js"), undefined);
  assert.strictEqual(await w.get("/rest/whoami"), undefined);
});
