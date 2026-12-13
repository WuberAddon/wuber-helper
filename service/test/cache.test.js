import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import worker from "../src/index.js";
import { createListHandler } from "../src/lists.js";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";

const BASE = "https://helper.wuber.io";
const list = createListHandler({ listStore: { getList: async () => ({ body: '{"v":1}', made: 1 }) } });

test("Cloudflare's cache is on in front of the Worker", () => {
  const toml = readFileSync(new URL("../wrangler.toml", import.meta.url), "utf8");
  assert.match(toml, /^\[cache\]\r?\nenabled = true\r?$/m);
  assert.equal(typeof worker.fetch, "function");
});

test("a list may be kept a minute by Cloudflare and 5 seconds by anyone else", async () => {
  for (const headers of [{}, { "if-none-match": (await list(new Request(`${BASE}/v1/list/EU-PvE/H.json`))).headers.get("etag") }]) {
    const res = await list(new Request(`${BASE}/v1/list/EU-PvE/H.json`, { headers }));
    assert.equal(res.headers.get("cloudflare-cdn-cache-control"), "public, max-age=60");
    assert.equal(res.headers.get("cache-control"), "public, max-age=5");
  }
});

// Without a Cache-Control of their own, Workers Cache would keep 404 and 200 answers by its own rules.
test("nothing else is cached unless it says so", async () => {
  const handler = createHandler({ store: createFakeStore(), env: {} });
  for (const res of [
    await handler(new Request(`${BASE}/nothing`)),
    await list(new Request(`${BASE}/v1/list/XX/H.json`)),
    await handler(new Request(`${BASE}/v1/helper/latest`)),
  ]) {
    assert.equal(res.status, 404);
    assert.equal(res.headers.get("cache-control"), "no-store");
  }
});
