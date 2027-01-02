import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import worker from "../src/index.js";
import { normalizeAddressKey } from "../src/address.js";

const BASE = "https://helper.wuber.io";
/** Any use of a database or a body fails the test. */
const shut = new Proxy({}, { get() { throw new Error("storage touched"); } });
const env = { DB: shut, BUGS: shut, BUG_INBOX: "on", INSTALL_SALT: "test-salt-16-chars-ok" };
const ask = async (path, init) => {
  const req = new Request(BASE + path, init);
  const res = await worker.fetch(req, env, {});
  assert.equal(req.bodyUsed, false);
  return res;
};

test("what an old Helper sends is answered, never read, never kept", async () => {
  for (const path of ["/v1/send", "/v1/forget"]) {
    const res = await ask(path, { method: "POST", body: '{"v":1}' });
    assert.equal(res.status, 200);
    assert.deepEqual(await res.json(), { ok: true });
    assert.equal(res.headers.get("cache-control"), "no-store");
  }
});

test("lists, servers, versions, feedback and strikes are gone", async () => {
  for (const [path, method] of [["/v1/list/EU-PvE/H.json", "GET"], ["/v1/servers", "GET"], ["/v1/helper/latest", "GET"], ["/v1/feedback", "POST"], ["/v1/strike", "POST"], ["/", "GET"]]) {
    const res = await ask(path, method === "POST" ? { method, body: "{}" } : { method });
    assert.equal(res.status, 404, path);
    assert.deepEqual(await res.json(), { ok: false, why: "not_found" });
    assert.equal(res.headers.get("cache-control"), "no-store");
  }
});

test("the removal form learns that the name is on no list", async () => {
  const origin = "https://wuber.io";
  assert.equal((await ask("/v1/takeoff", { method: "OPTIONS", headers: { origin } })).status, 204);
  const res = await ask("/v1/takeoff", { method: "POST", headers: { origin }, body: "{}" });
  assert.deepEqual(await res.json(), { ok: true, removed: false });
  assert.equal(res.headers.get("access-control-allow-origin"), origin);
  assert.equal((await ask("/v1/takeoff", { method: "POST", headers: { origin: "https://example.test" }, body: "{}" })).status, 404);
});

test("Cloudflare's cache is on in front of the Worker", () => {
  assert.match(readFileSync(new URL("../wrangler.toml", import.meta.url), "utf8"), /^\[cache\]\r?\nenabled = true\r?$/m);
});

test("one home line is one address", () => {
  assert.equal(normalizeAddressKey(" 192.0.2.7 "), "192.0.2.7");
  assert.equal(normalizeAddressKey("2001:db8:1:2::1"), normalizeAddressKey("2001:db8:1:2:ffff::9"));
  assert.notEqual(normalizeAddressKey("2001:db8:1:200::1"), normalizeAddressKey("2001:db8:1:300::1"));
  assert.equal(normalizeAddressKey("::ffff:192.0.2.7"), normalizeAddressKey("192.0.2.7"));
  assert.equal(normalizeAddressKey("no:good"), "unknown");
});
