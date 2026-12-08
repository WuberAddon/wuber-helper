import test from "node:test";
import assert from "node:assert/strict";
import {
  MAX_SEEN_FUTURE_SKEW_SEC,
  SEEN_WINDOW_SEC,
  MAX_SEEN_PLACE,
  MAX_SENDS_PER_ADDR_HOUR,
  MAX_DAILY_WRITES,
  checkSeenEntry,
} from "../src/check.js";
import { createHandler, normalizeAddressKey } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";

const INSTALL_A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const INSTALL_B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
const ENV = { ADMIN_TOKEN: "secret-admin", INSTALL_SALT: "test-salt-16-chars-ok" };

function post(path, body, headers = {}) {
  return new Request(`https://helper.wuber.io${path}`, {
    method: "POST",
    headers: { "content-type": "application/json", ...headers },
    body: JSON.stringify(body),
  });
}

test("item 4: checkSeenEntry caps place, future skew, and 30-day age window", () => {
  assert.equal(MAX_SEEN_FUTURE_SKEW_SEC, 600);
  assert.equal(SEEN_WINDOW_SEC, 30 * 86400);
  assert.equal(MAX_SEEN_PLACE, 100000);

  const nowSec = 1765091400;
  const base = { name: "Mia Farwalker", realm: "EU-PvE", faction: "H", at: nowSec, place: 5 };
  assert.ok(checkSeenEntry(base, nowSec));
  assert.ok(checkSeenEntry({ ...base, place: MAX_SEEN_PLACE }, nowSec));
  assert.equal(checkSeenEntry({ ...base, place: MAX_SEEN_PLACE + 1 }, nowSec), null);

  assert.ok(checkSeenEntry({ ...base, at: nowSec + MAX_SEEN_FUTURE_SKEW_SEC }, nowSec));
  assert.equal(checkSeenEntry({ ...base, at: nowSec + MAX_SEEN_FUTURE_SKEW_SEC + 1 }, nowSec), null);

  assert.ok(checkSeenEntry({ ...base, at: nowSec - SEEN_WINDOW_SEC }, nowSec));
  assert.equal(checkSeenEntry({ ...base, at: nowSec - SEEN_WINDOW_SEC - 1 }, nowSec), null);
});

test("item 5: normalizeAddressKey groups IPv6 /64, handles IPv4-mapped, and enforces per-address hourly send limit", async () => {
  assert.equal(MAX_SENDS_PER_ADDR_HOUR, 60);
  assert.equal(MAX_DAILY_WRITES, 50000);

  assert.equal(normalizeAddressKey(" 203.0.113.42 "), "203.0.113.42");
  assert.equal(normalizeAddressKey("2001:db8:abcd:12::1"), "2001:0db8:abcd:0012::/64");
  assert.equal(normalizeAddressKey("2001:0db8:abcd:0012:ffff::99"), "2001:0db8:abcd:0012::/64");
  assert.equal(normalizeAddressKey("::ffff:192.0.2.10"), "192.0.2.10");
  assert.equal(normalizeAddressKey(""), "unknown");
  assert.equal(normalizeAddressKey(null), "unknown");

  const store = createFakeStore();
  let nowSec = 1765091400;
  const sendCounters = new Map();
  const handler = createHandler({ store, env: ENV, now: () => nowSec, sendCounters });

  // 60 sends across two different installs from the same IPv6 /64 prefix succeed, 61st is 429
  for (let i = 0; i < 60; i++) {
    const install = i % 2 === 0 ? INSTALL_A : INSTALL_B;
    const ip = `2001:db8:abcd:12::${(i + 1).toString(16)}`;
    const r = await handler(post("/v1/send", { v: 1, install, chars: [] }, { "cf-connecting-ip": ip }));
    assert.equal(r.status, 200);
  }
  const r61 = await handler(
    post("/v1/send", { v: 1, install: INSTALL_A, chars: [] }, { "cf-connecting-ip": "2001:db8:abcd:12::ff" }),
  );
  assert.equal(r61.status, 429);

  // Different IPv6 /64 is unaffected
  const rOther = await handler(
    post("/v1/send", { v: 1, install: INSTALL_A, chars: [] }, { "cf-connecting-ip": "2001:db8:abcd:13::1" }),
  );
  assert.equal(rOther.status, 200);

  // When sendCounters > 5000, expired entries are pruned without clearing active-hour entries
  for (let i = 0; i < 5005; i++) {
    sendCounters.set(`stale-${i}`, { hour: Math.floor(nowSec / 3600) - 1, count: 1 });
  }
  const rAfterPrune = await handler(
    post("/v1/send", { v: 1, install: INSTALL_A, chars: [] }, { "cf-connecting-ip": "2001:db8:abcd:12::1" }),
  );
  assert.equal(rAfterPrune.status, 429);
  assert.ok(sendCounters.size < 100);
});

test("item 5: daily write-budget guard refuses /v1/send at limit while /v1/takeoff, /v1/forget, /v1/strike keep working", async () => {
  const store = createFakeStore();
  const handler = createHandler({ store, env: ENV, now: () => 1765091400, maxDailyWrites: 2 });

  const r1 = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }, { "cf-connecting-ip": "198.51.100.1" }),
  );
  assert.equal(r1.status, 200);

  const r2 = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      chars: [{ name: "Dan Oakhollow", realm: "EU-PvE", faction: "H", role: "r" }],
    }, { "cf-connecting-ip": "198.51.100.2" }),
  );
  assert.equal(r2.status, 200);

  const r3 = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [],
    }, { "cf-connecting-ip": "198.51.100.1" }),
  );
  assert.equal(r3.status, 429);
  assert.deepEqual(await r3.json(), { ok: false, why: "daily_budget" });

  // Takeoff, forget, and strike keep working
  const rTakeoff = await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "cf-connecting-ip": "198.51.100.3" }),
  );
  assert.equal(rTakeoff.status, 200);

  const rForget = await handler(post("/v1/forget", { v: 1, install: INSTALL_B }));
  assert.equal(rForget.status, 200);

  const rStrike = await handler(
    post("/v1/strike", { name: "Dan Oakhollow", realm: "EU-PvE", undo: false }, { authorization: "Bearer secret-admin" }),
  );
  assert.equal(rStrike.status, 200);
});

test("item 6: takeoff enforces content-type and sec-fetch-site, groups IPv6 /64, ignores unlisted names, and locks after second takeoff", async () => {
  const store = createFakeStore();
  const handler = createHandler({ store, env: ENV, now: () => 1765091400 });

  // Non-JSON content-type rejected with 403
  const badCt = await handler(
    new Request("https://helper.wuber.io/v1/takeoff", {
      method: "POST",
      headers: { origin: "https://wuber.io", "content-type": "text/plain" },
      body: JSON.stringify({ name: "Mia Farwalker", realm: "EU-PvE" }),
    }),
  );
  assert.equal(badCt.status, 403);

  // sec-fetch-site !== "same-site" rejected with 403, "same-site" allowed
  const badFetchSite = await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "cross-site" }),
  );
  assert.equal(badFetchSite.status, 403);

  const okFetchSite = await handler(
    post("/v1/takeoff", { name: "Ghost Nobody", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site", "cf-connecting-ip": "2001:db8:1:2::1" }),
  );
  assert.equal(okFetchSite.status, 200);

  // Taking off an unlisted name does not pollute removed
  assert.equal(await store.isRemoved("EU-PvE", "ghost nobody"), null);

  // List Mia, take off once -> relist once -> take off second time -> site_final (cannot relist, only strike undo clears)
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }, { "cf-connecting-ip": "198.51.100.10" }),
  );

  await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "cf-connecting-ip": "2001:db8:1:2::2" }),
  );
  assert.equal((await store.isRemoved("EU-PvE", "mia farwalker")).why, "site");

  // First relist by owner succeeds and sets why = 'site_relisted'
  const relist1 = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d", relist: true }],
    }, { "cf-connecting-ip": "198.51.100.10" }),
  );
  assert.deepEqual(await relist1.json(), { ok: true });
  assert.ok(store.getName("EU-PvE", "H", "mia farwalker"));
  assert.equal((await store.isRemoved("EU-PvE", "mia farwalker")).why, "site_relisted");

  // Second takeoff upgrades to site_final
  await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "cf-connecting-ip": "2001:db8:1:2::3" }),
  );
  assert.equal((await store.isRemoved("EU-PvE", "mia farwalker")).why, "site_final");

  // Owner cannot relist after site_final
  const relist2 = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d", relist: true }],
    }, { "cf-connecting-ip": "198.51.100.10" }),
  );
  assert.deepEqual(await relist2.json(), { ok: true });
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);

  // Strike undo clears site_final
  await handler(
    post("/v1/strike", { name: "Mia Farwalker", realm: "EU-PvE", undo: true }, { authorization: "Bearer secret-admin" }),
  );
  assert.equal(await store.isRemoved("EU-PvE", "mia farwalker"), null);

  // IPv6 /64 shares takeoff limit (3 already used above from 2001:db8:1:2::/64)
  for (let i = 4; i <= 20; i++) {
    const r = await handler(
      post("/v1/takeoff", { name: "Ghost Nobody", realm: "EU-PvE" }, { origin: "https://wuber.io", "cf-connecting-ip": `2001:db8:1:2::${i}` }),
    );
    assert.equal(r.status, 200);
  }
  const r21 = await handler(
    post("/v1/takeoff", { name: "Ghost Nobody", realm: "EU-PvE" }, { origin: "https://wuber.io", "cf-connecting-ip": "2001:db8:1:2::99" }),
  );
  assert.equal(r21.status, 429);
});
