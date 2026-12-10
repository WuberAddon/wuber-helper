import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";

const INSTALL = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const BASE = { ADMIN_TOKEN: "secret-admin", INSTALL_SALT: "test-salt-16-chars-ok", HELPER_LATEST: "1.0.7" };
const GATED = { ...BASE, HELPER_MIN_VERSION: "1.0.6" };
const NOW = 1765000000;
const DAY = Math.floor(NOW / 86400);
const UPDATE = { latest: "1.0.7", url: "https://wuber.io/helper/" };
const MIA = { name: "Mia Farwalker", realm: "EU-PvE", faction: "H" };

function setup(env) {
  const store = createFakeStore();
  return { store, handler: createHandler({ store, env, now: () => NOW }) };
}

function send(version, extra = {}) {
  const headers = { "content-type": "application/json" };
  if (version !== null) headers["x-wuber-helper"] = version;
  return new Request("https://helper.wuber.io/v1/send", {
    method: "POST",
    headers,
    body: JSON.stringify({ v: 1, install: INSTALL, chars: [{ ...MIA, role: "d" }], off: [], seen: [], ...extra }),
  });
}

const latest = () => new Request("https://helper.wuber.io/v1/helper/latest");
const listed = (store) => store.getName("EU-PvE", "H", "mia farwalker");

test("latest answers the configured version and download page", async () => {
  const res = await setup(BASE).handler(latest());
  assert.equal(res.status, 200);
  assert.deepEqual(await res.json(), UPDATE);
});

test("latest is not found when no valid version is configured", async () => {
  for (const HELPER_LATEST of [undefined, "", "soon"]) {
    const res = await setup({ ...BASE, HELPER_LATEST }).handler(latest());
    assert.equal(res.status, 404);
  }
});

test("with a minimum set, no version or an older one is answered 200 and not stored", async () => {
  for (const version of [null, "1.0.5", "0.9.9", "garbage"]) {
    const { store, handler } = setup(GATED);
    const res = await handler(send(version));
    assert.equal(res.status, 200, String(version));
    assert.deepEqual(await res.json(), { ok: true, update: UPDATE });
    assert.equal(listed(store), null, String(version));
  }
});

test("with a minimum set, that version and newer are stored", async () => {
  for (const version of ["1.0.6", "1.0.7", "1.0.10", "2.0.0"]) {
    const { store, handler } = setup(GATED);
    assert.equal((await handler(send(version))).status, 200);
    assert.equal(listed(store).role, "d", version);
  }
});

test("with no minimum set, a Helper that sends no version is still stored", async () => {
  for (const HELPER_MIN_VERSION of [undefined, ""]) {
    const { store, handler } = setup({ ...BASE, HELPER_MIN_VERSION });
    const res = await handler(send(null));
    assert.deepEqual(await res.json(), { ok: true, update: UPDATE });
    assert.equal(listed(store).role, "d");
  }
});

test("a current Helper gets no update field", async () => {
  const res = await setup(GATED).handler(send("1.0.7"));
  assert.deepEqual(await res.json(), { ok: true });
});

test("an old Helper can still take its names off", async () => {
  const { store, handler } = setup(GATED);
  await handler(send("1.0.7"));
  const res = await handler(send(null, { chars: [], off: [MIA] }));
  assert.equal(res.status, 200);
  assert.equal(listed(store), null);
});

test("uploads are counted per day and version, with nothing else kept", async () => {
  const { store, handler } = setup(GATED);
  for (const v of [null, null, "1.0.5", "1.0.7", "<script>"]) await handler(send(v));
  assert.deepEqual(store.versionCounts(), [
    { day: DAY, version: "1.0.5", sends: 1, dropped: 1 },
    { day: DAY, version: "1.0.7", sends: 1, dropped: 0 },
    { day: DAY, version: "none", sends: 3, dropped: 3 },
  ]);
});

test("a failing counter does not fail the upload", async () => {
  const { store, handler } = setup(GATED);
  store.countVersion = async () => { throw new Error("no such table"); };
  assert.equal((await handler(send("1.0.7"))).status, 200);
  assert.equal(listed(store).role, "d");
});

test("the shipped config names a latest version and does not yet drop uploads", () => {
  const toml = readFileSync(new URL("../wrangler.toml", import.meta.url), "utf8");
  assert.match(toml, /^HELPER_LATEST = "\d+\.\d+\.\d+"$/m);
  assert.match(toml, /^HELPER_MIN_VERSION = ""$/m);
});
